using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace OcRequests;

/// <summary>One /request-oc request and where its two messages are.</summary>
public sealed record OcRequest(
    long Id,
    ulong RequesterId,
    int Level,
    ulong OriginChannelId,
    ulong OriginMessageId,
    ulong AdminChannelId,
    ulong AdminMessageId,
    string Status);       // "pending", "accepted" or "denied"

/// <summary>Saves the requests, so the buttons keep working after a bot restart.</summary>
public sealed class OcStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS oc_requests (
    id                 INTEGER PRIMARY KEY AUTOINCREMENT,
    requester_id       INTEGER NOT NULL,
    level              INTEGER NOT NULL,
    origin_channel_id  INTEGER NOT NULL,
    origin_message_id  INTEGER NOT NULL DEFAULT 0,
    admin_channel_id   INTEGER NOT NULL DEFAULT 0,
    admin_message_id   INTEGER NOT NULL DEFAULT 0,
    status             TEXT    NOT NULL DEFAULT 'pending',
    decided_by         INTEGER,
    note               TEXT,
    created_at         INTEGER NOT NULL
);";

    private const string Columns =
        "id, requester_id, level, origin_channel_id, origin_message_id, admin_channel_id, admin_message_id, status";

    private readonly string _path;

    public OcStore(string databasePath = "oc.db") => _path = databasePath;

    public long Create(ulong requesterId, int level, ulong originChannelId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT INTO oc_requests (requester_id, level, origin_channel_id, created_at)
VALUES ($user, $level, $channel, $now);
SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$user", (long)requesterId);
        cmd.Parameters.AddWithValue("$level", level);
        cmd.Parameters.AddWithValue("$channel", (long)originChannelId);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return (long)cmd.ExecuteScalar()!;
    }

    public void SetMessages(long id, ulong originMessageId, ulong adminChannelId, ulong adminMessageId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
UPDATE oc_requests
SET origin_message_id = $origin, admin_channel_id = $adminChannel, admin_message_id = $admin
WHERE id = $id";
        cmd.Parameters.AddWithValue("$origin", (long)originMessageId);
        cmd.Parameters.AddWithValue("$adminChannel", (long)adminChannelId);
        cmd.Parameters.AddWithValue("$admin", (long)adminMessageId);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public OcRequest? Get(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM oc_requests WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new OcRequest(
            reader.GetInt64(0),
            (ulong)reader.GetInt64(1),
            (int)reader.GetInt64(2),
            (ulong)reader.GetInt64(3),
            (ulong)reader.GetInt64(4),
            (ulong)reader.GetInt64(5),
            (ulong)reader.GetInt64(6),
            reader.GetString(7));
    }

    /// <summary>Accepts or denies a request that is still pending. False if someone decided it first.</summary>
    public bool TryDecide(long id, bool accepted, ulong adminId, string? note)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
UPDATE oc_requests SET status = $status, decided_by = $admin, note = $note
WHERE id = $id AND status = 'pending'";
        cmd.Parameters.AddWithValue("$status", accepted ? "accepted" : "denied");
        cmd.Parameters.AddWithValue("$admin", (long)adminId);
        cmd.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    private SqliteConnection Open()
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 30,
        }.ToString());

        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = Schema;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
