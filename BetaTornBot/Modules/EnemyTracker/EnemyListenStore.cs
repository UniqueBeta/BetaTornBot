using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace EnemyTracker;

/// <summary>Who (Discord user) listens to which enemy, and until when. Saved, so listens survive a bot restart.</summary>
/// <param name="WarId">The ranked war the listen was made in.</param>
/// <param name="ExpiresAt">The end time the person asked for (unix seconds), or null for "until the war ends".</param>
/// <param name="ChannelId">The Discord channel /listen-enemy was used in. Null for listens saved before alerts went to channels.</param>
public sealed record EnemyListen(ulong UserId, long EnemyId, string EnemyName, long? WarId, long? ExpiresAt, ulong? ChannelId);

public sealed class EnemyListenStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS enemy_listens (
    user_id     INTEGER NOT NULL,   -- Discord user id
    enemy_id    INTEGER NOT NULL,   -- Torn player id
    enemy_name  TEXT    NOT NULL,
    created_at  INTEGER NOT NULL,
    war_id      INTEGER,            -- the ranked war it was made in
    expires_at  INTEGER,            -- NULL = until that war ends
    channel_id  INTEGER,            -- where the alerts are posted
    PRIMARY KEY (user_id, enemy_id)
);
CREATE INDEX IF NOT EXISTS idx_enemy_listens_enemy ON enemy_listens(enemy_id);
";

    private const string Columns = "user_id, enemy_id, enemy_name, war_id, expires_at, channel_id";

    private readonly string _path;

    public EnemyListenStore(string databasePath = EnemyTrackerSettings.DefaultDatabasePath)
    {
        _path = databasePath;
    }

    /// <summary>
    /// Starts listening, or changes the end time of an existing listen. Returns true if it is a new listen.
    /// </summary>
    /// <param name="warId">The ranked war that is running now. The listen ends with it unless there is an end time.</param>
    /// <param name="expiresAt">When to stop (unix seconds), or null to listen until the war ends.</param>
    /// <param name="channelId">The channel the alerts for this listen are posted in.</param>
    public bool Add(ulong userId, long enemyId, string enemyName, long? warId, long? expiresAt, ulong channelId)
    {
        using var conn = Open();

        bool isNew;
        using (var exists = conn.CreateCommand())
        {
            exists.CommandText = "SELECT 1 FROM enemy_listens WHERE user_id = $user AND enemy_id = $enemy";
            exists.Parameters.AddWithValue("$user", (long)userId);
            exists.Parameters.AddWithValue("$enemy", enemyId);
            isNew = exists.ExecuteScalar() is null;
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT INTO enemy_listens (user_id, enemy_id, enemy_name, created_at, war_id, expires_at, channel_id)
VALUES ($user, $enemy, $name, $now, $war, $expires, $channel)
ON CONFLICT(user_id, enemy_id) DO UPDATE SET
    enemy_name = excluded.enemy_name,
    war_id = excluded.war_id,
    expires_at = excluded.expires_at,
    channel_id = excluded.channel_id";
        cmd.Parameters.AddWithValue("$user", (long)userId);
        cmd.Parameters.AddWithValue("$enemy", enemyId);
        cmd.Parameters.AddWithValue("$name", enemyName);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$war", (object?)warId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$expires", (object?)expiresAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$channel", (long)channelId);
        cmd.ExecuteNonQuery();

        return isNew;
    }

    /// <summary>Stops listening. Returns false if the user wasn't listening to that enemy.</summary>
    public bool Remove(ulong userId, long enemyId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM enemy_listens WHERE user_id = $user AND enemy_id = $enemy";
        cmd.Parameters.AddWithValue("$user", (long)userId);
        cmd.Parameters.AddWithValue("$enemy", enemyId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public List<EnemyListen> ForUser(ulong userId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM enemy_listens WHERE user_id = $user ORDER BY enemy_name";
        cmd.Parameters.AddWithValue("$user", (long)userId);
        return Read(cmd);
    }

    public List<EnemyListen> All()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM enemy_listens";
        return Read(cmd);
    }

    /// <summary>Removes listens whose end time has passed.</summary>
    public int DeleteExpired(long now)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM enemy_listens WHERE expires_at IS NOT NULL AND expires_at <= $now";
        cmd.Parameters.AddWithValue("$now", now);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Removes the listens that have no end time of their own once their war is over: that is, when no war
    /// is running, or a different one is. Listens with an end time are left for <see cref="DeleteExpired"/>.
    /// </summary>
    /// <param name="currentWarId">The ranked war running now, or null if none.</param>
    public int DeleteFromEndedWars(long? currentWarId)
    {
        using var conn = Open();

        if (currentWarId is not null)
        {
            // Listens saved before wars were recorded belong to the war that is running now.
            using var adopt = conn.CreateCommand();
            adopt.CommandText = "UPDATE enemy_listens SET war_id = $war WHERE war_id IS NULL";
            adopt.Parameters.AddWithValue("$war", currentWarId.Value);
            adopt.ExecuteNonQuery();
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
DELETE FROM enemy_listens
WHERE expires_at IS NULL
  AND ($war IS NULL OR war_id IS NULL OR war_id <> $war)";
        cmd.Parameters.AddWithValue("$war", (object?)currentWarId ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private static List<EnemyListen> Read(SqliteCommand cmd)
    {
        var listens = new List<EnemyListen>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            listens.Add(new EnemyListen(
                (ulong)reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.IsDBNull(5) ? null : (ulong)reader.GetInt64(5)));
        }
        return listens;
    }

    private SqliteConnection Open()
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 30,
        };

        var connection = new SqliteConnection(builder.ToString());
        try
        {
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = Schema;
                command.ExecuteNonQuery();
            }

            // Earlier versions of this table had no war, end time or channel.
            EnsureColumn(connection, "war_id", "INTEGER");
            EnsureColumn(connection, "expires_at", "INTEGER");
            EnsureColumn(connection, "channel_id", "INTEGER");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // Table and column names are fixed strings from this file, never user input.
    private static void EnsureColumn(SqliteConnection connection, string column, string definition)
    {
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(enemy_listens)";
            using var reader = info.ExecuteReader();
            while (reader.Read())
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    return;
        }

        try
        {
            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE enemy_listens ADD COLUMN {column} {definition}";
            alter.ExecuteNonQuery();
        }
        catch (SqliteException ex) when (ex.Message.Contains("duplicate column", StringComparison.OrdinalIgnoreCase))
        {
            // Another connection added it between our check and the ALTER. That's fine.
        }
    }
}
