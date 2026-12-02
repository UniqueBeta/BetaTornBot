using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace BountyService;

/// <summary>One /bountyme request that needed help, and who took it.</summary>
public sealed record BountyRequest(
    long Id,
    ulong DiscordUserId,
    long TornId,
    string TornName,
    long HospitalEnd,
    long WantedEnd,
    long ExpectedOut,
    int BountyCount,
    ulong? TakenBy,
    string? TakenByName,
    string? TakenJob,      // "bounty" or "attack": which button they pressed
    string? CloseReason,   // null while running; else "ended" (/endearly), "covered" or "expired"
    ulong ChannelId,
    ulong MessageId,
    long TakenAt,            // when the current person took it (unix seconds)
    long ClaimHospitalEnd,   // the hospital end at that moment, to see if it grew
    int ClaimBountyCount)    // the bounty count at that moment, to see if it grew
{
    public bool Ended => CloseReason is not null;
    public bool IsOpen => TakenBy is null && CloseReason is null;
}

/// <summary>Saves the requests, so the buttons keep working after a bot restart.</summary>
public sealed class BountyStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS bounty_requests (
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    discord_user_id  INTEGER NOT NULL,
    torn_id          INTEGER NOT NULL,
    torn_name        TEXT    NOT NULL,
    hospital_end     INTEGER NOT NULL,
    wanted_end       INTEGER NOT NULL,
    expected_out     INTEGER NOT NULL,
    bounty_count     INTEGER NOT NULL,
    created_at       INTEGER NOT NULL,
    taken_by         INTEGER,
    taken_by_name    TEXT,
    taken_job        TEXT,
    ended            INTEGER NOT NULL DEFAULT 0,
    channel_id       INTEGER NOT NULL DEFAULT 0,
    message_id       INTEGER NOT NULL DEFAULT 0,
    close_reason     TEXT,
    taken_at            INTEGER NOT NULL DEFAULT 0,
    claim_hospital_end  INTEGER NOT NULL DEFAULT 0,
    claim_bounty_count  INTEGER NOT NULL DEFAULT 0,
    claim_checked       INTEGER NOT NULL DEFAULT 0
);
";

    private const string Columns =
        "id, discord_user_id, torn_id, torn_name, hospital_end, wanted_end, expected_out, bounty_count, " +
        "taken_by, taken_by_name, taken_job, close_reason, channel_id, message_id, " +
        "taken_at, claim_hospital_end, claim_bounty_count";

    private readonly string _path;

    public BountyStore(string databasePath = BountySettings.DefaultDatabasePath)
    {
        _path = databasePath;
    }

    /// <summary>Saves a new request and returns its id (used in the buttons).</summary>
    public long Create(ulong discordUserId, long tornId, string tornName, BountyAssessment assessment)
    {
        using var conn = Open();

        using (var cleanup = conn.CreateCommand())
        {
            cleanup.CommandText = "DELETE FROM bounty_requests WHERE created_at < $cutoff";
            cleanup.Parameters.AddWithValue("$cutoff",
                DateTimeOffset.UtcNow.AddDays(-BountySettings.KeepRequestsDays).ToUnixTimeSeconds());
            cleanup.ExecuteNonQuery();
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT INTO bounty_requests
    (discord_user_id, torn_id, torn_name, hospital_end, wanted_end, expected_out, bounty_count, created_at)
VALUES
    ($user, $torn, $name, $hospital, $wanted, $expected, $count, $now);
SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$user", (long)discordUserId);
        cmd.Parameters.AddWithValue("$torn", tornId);
        cmd.Parameters.AddWithValue("$name", tornName);
        cmd.Parameters.AddWithValue("$hospital", assessment.HospitalEnd);
        cmd.Parameters.AddWithValue("$wanted", assessment.WantedEnd);
        cmd.Parameters.AddWithValue("$expected", assessment.ExpectedOut);
        cmd.Parameters.AddWithValue("$count", assessment.BountyCount);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return (long)cmd.ExecuteScalar()!;
    }

    public BountyRequest? Get(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM bounty_requests WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        return Read(reader);
    }

    private static BountyRequest Read(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        (ulong)reader.GetInt64(1),
        reader.GetInt64(2),
        reader.GetString(3),
        reader.GetInt64(4),
        reader.GetInt64(5),
        reader.GetInt64(6),
        (int)reader.GetInt64(7),
        reader.IsDBNull(8) ? null : (ulong)reader.GetInt64(8),
        reader.IsDBNull(9) ? null : reader.GetString(9),
        reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetString(11),
        (ulong)reader.GetInt64(12),
        (ulong)reader.GetInt64(13),
        reader.GetInt64(14),
        reader.GetInt64(15),
        (int)reader.GetInt64(16));

    /// <summary>Remembers which Discord message shows this request, so /endearly can edit it.</summary>
    public void SetMessage(long id, ulong channelId, ulong messageId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE bounty_requests SET channel_id = $channel, message_id = $message WHERE id = $id";
        cmd.Parameters.AddWithValue("$channel", (long)channelId);
        cmd.Parameters.AddWithValue("$message", (long)messageId);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Ends every request this person still has running and returns them, so their messages can be updated.
    /// A request that someone already took is ended too: they no longer need the help.
    /// </summary>
    public System.Collections.Generic.List<BountyRequest> EndAll(ulong discordUserId)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();

        var ended = new System.Collections.Generic.List<BountyRequest>();
        using (var select = conn.CreateCommand())
        {
            select.Transaction = tx;
            select.CommandText = $"SELECT {Columns} FROM bounty_requests WHERE discord_user_id = $user AND ended = 0";
            select.Parameters.AddWithValue("$user", (long)discordUserId);
            using var reader = select.ExecuteReader();
            while (reader.Read()) ended.Add(Read(reader));
        }

        using (var update = conn.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = "UPDATE bounty_requests SET ended = 1, close_reason = 'ended' WHERE discord_user_id = $user AND ended = 0";
            update.Parameters.AddWithValue("$user", (long)discordUserId);
            update.ExecuteNonQuery();
        }

        tx.Commit();
        return ended;
    }

    /// <summary>Requests that are still running (not ended, covered or expired).</summary>
    public System.Collections.Generic.List<BountyRequest> ListRunning()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM bounty_requests WHERE ended = 0";

        var list = new System.Collections.Generic.List<BountyRequest>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(Read(reader));
        return list;
    }

    /// <summary>Closes a running request. Returns false if it was already closed.</summary>
    public bool Close(long id, string reason)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE bounty_requests SET ended = 1, close_reason = $reason WHERE id = $id AND ended = 0";
        cmd.Parameters.AddWithValue("$reason", reason);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Saves new numbers after a recheck.</summary>
    public void UpdateAssessment(long id, long hospitalEnd, long expectedOut, int bountyCount)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
UPDATE bounty_requests SET hospital_end = $hospital, expected_out = $expected, bounty_count = $count
WHERE id = $id AND ended = 0";
        cmd.Parameters.AddWithValue("$hospital", hospitalEnd);
        cmd.Parameters.AddWithValue("$expected", expectedOut);
        cmd.Parameters.AddWithValue("$count", bountyCount);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Taken requests whose person has had long enough to finish, and who haven't been checked yet.</summary>
    public System.Collections.Generic.List<BountyRequest> ListClaimsDue(long now, long delaySeconds)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"SELECT {Columns} FROM bounty_requests
WHERE ended = 0 AND taken_by IS NOT NULL AND claim_checked = 0 AND taken_at + $delay <= $now";
        cmd.Parameters.AddWithValue("$delay", delaySeconds);
        cmd.Parameters.AddWithValue("$now", now);

        var list = new System.Collections.Generic.List<BountyRequest>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(Read(reader));
        return list;
    }

    /// <summary>The person finished (or can't be checked): don't look at this claim again.</summary>
    public void MarkClaimChecked(long id, ulong userId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE bounty_requests SET claim_checked = 1 WHERE id = $id AND taken_by = $user";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$user", (long)userId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Takes the request back from a person who didn't finish, so it is open again.
    /// Only works if that same person still holds it.
    /// </summary>
    public bool Release(long id, ulong userId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
UPDATE bounty_requests
SET taken_by = NULL, taken_by_name = NULL, taken_job = NULL, taken_at = 0, claim_checked = 0
WHERE id = $id AND taken_by = $user AND ended = 0";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$user", (long)userId);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Gives the request to a person, but only if nobody has taken it and it hasn't ended. The check and the
    /// save are one statement, so two people clicking at the same moment can't both get it.
    /// </summary>
    /// <param name="job">"bounty" or "attack": the button they pressed.</param>
    /// <returns>True if this person got it.</returns>
    public bool TryClaim(long id, string job, ulong userId, string userName)
    {
        if (job is not ("bounty" or "attack"))
            throw new ArgumentException("Unknown job.", nameof(job));

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
UPDATE bounty_requests
SET taken_by = $user, taken_by_name = $name, taken_job = $job,
    taken_at = $now, claim_hospital_end = hospital_end, claim_bounty_count = bounty_count, claim_checked = 0
WHERE id = $id AND taken_by IS NULL AND ended = 0";
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$user", (long)userId);
        cmd.Parameters.AddWithValue("$name", userName);
        cmd.Parameters.AddWithValue("$job", job);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    // Adds a column to a table made by an older version of this file.
    private static void EnsureColumn(SqliteConnection conn, string column, string type)
    {
        using (var check = conn.CreateCommand())
        {
            check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('bounty_requests') WHERE name = $name";
            check.Parameters.AddWithValue("$name", column);
            if ((long)check.ExecuteScalar()! > 0) return;
        }

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE bounty_requests ADD COLUMN {column} {type}";
        alter.ExecuteNonQuery();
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
            using var command = connection.CreateCommand();
            command.CommandText = Schema;
            command.ExecuteNonQuery();
            EnsureColumn(connection, "close_reason", "TEXT");
            EnsureColumn(connection, "taken_at", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "claim_hospital_end", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "claim_bounty_count", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "claim_checked", "INTEGER NOT NULL DEFAULT 0");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
