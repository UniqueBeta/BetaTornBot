using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BetaTornBot.Shared;

namespace EnemyTracker;

/// <summary>Finds the enemy in the current ranked war and reads their members' hospital status.</summary>
internal sealed class EnemyClient
{
    private readonly TornApiClient _api;        // admin key: our own faction and war
    private readonly TornApiClient _publicApi;  // key pool: the enemy's members

    private long? _warId;
    private long? _enemyFactionId;
    private DateTimeOffset _enemyCheckedAt = DateTimeOffset.MinValue;

    /// <param name="adminKey">Only for finding our own faction and its war (a call every couple of minutes).</param>
    /// <param name="keys">The public key pool, used for the frequent calls that read the enemy's members.</param>
    public EnemyClient(HttpClient http, string adminKey, TornKeyPool keys)
    {
        _api = new TornApiClient(http, adminKey);
        _publicApi = new TornApiClient(http, keys);
    }

    /// <summary>The current ranked war and the members of the enemy faction in it. No members and no war id if none is running.</summary>
    public async Task<EnemySnapshot> GetEnemySnapshotAsync(CancellationToken ct)
    {
        long? enemyFactionId = await GetEnemyFactionIdAsync(ct);
        if (enemyFactionId is null) return new EnemySnapshot(null, new List<EnemyMember>());

        var root = await _publicApi.GetAsync($"v2/faction/{enemyFactionId}/members?striptags=true", ct);
        var members = new List<EnemyMember>();

        if (!root.TryGetProperty("members", out var list))
            throw new TornApiException("Torn returned no member list for the enemy faction.");

        if (list.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in list.EnumerateArray())
                if (m.TryGetProperty("id", out var id) && id.TryGetInt64(out long memberId))
                    members.Add(Parse(memberId, m));
        }
        else if (list.ValueKind == JsonValueKind.Object)      // older shape: an object keyed by id
        {
            foreach (var m in list.EnumerateObject())
                if (long.TryParse(m.Name, out long memberId))
                    members.Add(Parse(memberId, m.Value));
        }

        return new EnemySnapshot(_warId, members);
    }

    // The war that has not ended yet, and the faction in it that is not ours. Remembered for a couple of minutes.
    private async Task<long?> GetEnemyFactionIdAsync(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow - _enemyCheckedAt < EnemyTrackerSettings.EnemyFactionCache)
            return _enemyFactionId;

        long ourFactionId = await _api.GetFactionIdAsync(ct);
        var wars = await _api.GetRankedWarsAsync(ct);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var current = wars
            .Where(w => w.End == 0 || w.End > now)
            .OrderByDescending(w => w.Start)
            .FirstOrDefault();

        _warId = current?.Id;
        _enemyFactionId = current?.Factions.FirstOrDefault(f => f.Id != ourFactionId)?.Id;
        _enemyCheckedAt = DateTimeOffset.UtcNow;
        return _enemyFactionId;
    }

    private static EnemyMember Parse(long id, JsonElement m)
    {
        string state = "";
        string description = "";
        long until = 0;

        if (m.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object)
        {
            state = Text(status, "state");
            description = Text(status, "description");
            if (status.TryGetProperty("until", out var u) && u.ValueKind == JsonValueKind.Number && u.TryGetInt64(out long parsed))
                until = parsed;
        }

        int level = m.TryGetProperty("level", out var l) && l.TryGetInt32(out int parsedLevel) ? parsedLevel : 0;
        return new EnemyMember(id, Text(m, "name"), level, state, until, description);
    }

    private static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
