using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BetaTornBot.Shared;

namespace EnemyTracker;

/// <summary>Finds the enemy in the current ranked war and reads their members' hospital status.</summary>
internal sealed class EnemyClient
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly TornApiClient _api;

    private long? _warId;
    private long? _enemyFactionId;
    private DateTimeOffset _enemyCheckedAt = DateTimeOffset.MinValue;

    public EnemyClient(HttpClient http, string apiKey)
    {
        _http = http;
        _apiKey = apiKey;
        _api = new TornApiClient(http, apiKey);
    }

    /// <summary>The current ranked war and the members of the enemy faction in it. No members and no war id if none is running.</summary>
    public async Task<EnemySnapshot> GetEnemySnapshotAsync(CancellationToken ct)
    {
        long? enemyFactionId = await GetEnemyFactionIdAsync(ct);
        if (enemyFactionId is null) return new EnemySnapshot(null, new List<EnemyMember>());

        using var doc = await GetAsync($"https://api.torn.com/v2/faction/{enemyFactionId}/members?striptags=true", ct);
        var members = new List<EnemyMember>();

        if (!doc.RootElement.TryGetProperty("members", out var list))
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

    // One GET with a couple of retries when Torn says we're going too fast (HTTP 429 or error code 5).
    private async Task<JsonDocument> GetAsync(string url, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", _apiKey);

            using var response = await _http.SendAsync(request, ct);

            if ((int)response.StatusCode == 429 && attempt < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new TornApiException($"Torn returned HTTP {(int)response.StatusCode}.");

            var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                int code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out int parsed) ? parsed : 0;
                string message = Text(error, "error");
                doc.Dispose();

                if (code == 5 && attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), ct);
                    continue;
                }
                throw new TornApiException($"Torn API error {code}: {message}");
            }

            return doc;
        }
    }
}
