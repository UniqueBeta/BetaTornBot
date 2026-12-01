using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetaTornBot.Shared;

internal readonly record struct WarWindow(long? WarId, long From, long To);

internal sealed record RankedWarFaction(long Id, string Name);

internal sealed record RankedWarInfo(long Id, long Start, long End, IReadOnlyList<RankedWarFaction> Factions);

/// <summary>All communication with the Torn API lives here.</summary>
internal sealed class TornApiClient
{
    private const string BaseUrl = "https://api.torn.com/";

    private readonly HttpClient _http;
    private readonly string? _key;
    private readonly TornKeyPool? _pool;

    /// <summary>Every request uses this one key (staff commands that use ADMIN_KEY).</summary>
    public TornApiClient(HttpClient http, string apiKey)
    {
        _http = http;
        _key = apiKey;
    }

    /// <summary>Every request takes a key from the pool (commands anyone can use).</summary>
    public TornApiClient(HttpClient http, TornKeyPool pool)
    {
        _http = http;
        _pool = pool;
    }

    /// <summary>GET v2/faction/basic: the faction the API key belongs to.</summary>
    public async Task<long> GetFactionIdAsync(CancellationToken ct)
    {
        var json = await GetAsync("v2/faction/basic", ct);
        try
        {
            return json.GetProperty("basic").GetProperty("id").GetInt64();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            throw new TornApiException("Unexpected response from faction/basic (no basic.id).", ex);
        }
    }

    /// <summary>
    /// GET v2/faction/rankedwars: start/end of the given war, or of the latest finished one when
    /// <paramref name="warId"/> is null.
    /// </summary>
    public async Task<WarWindow> GetWarWindowAsync(long? warId, CancellationToken ct)
    {
        var json = await GetAsync("v2/faction/rankedwars", ct);

        List<JsonElement> wars;
        try
        {
            wars = json.GetProperty("rankedwars").EnumerateArray().ToList();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            throw new TornApiException("Unexpected response from faction/rankedwars (no rankedwars array).", ex);
        }

        JsonElement war;
        if (warId is long id)
        {
            war = wars.FirstOrDefault(w => ReadLong(w, "id") == id);
            if (war.ValueKind != JsonValueKind.Object)
                throw new TornApiException($"Ranked war {id} was not found for this faction.");
        }
        else
        {
            var finished = wars
                .Where(w => ReadLong(w, "end") is > 0)
                .OrderByDescending(w => ReadLong(w, "start") ?? 0)
                .ToList();
            if (finished.Count == 0)
                throw new TornApiException("No finished ranked wars found for this faction.");
            war = finished[0];
        }

        long start = ReadLong(war, "start") ?? throw new TornApiException("Ranked war has no start time.");
        long end = ReadLong(war, "end") is > 0 and long e ? e : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new WarWindow(ReadLong(war, "id"), start, end);
    }

    /// <summary>
    /// GET v2/faction/rankedwars: the war that is running right now (already started, no end time yet).
    /// The window ends "now", because the war is still going.
    /// </summary>
    public async Task<WarWindow> GetCurrentWarWindowAsync(CancellationToken ct)
    {
        var json = await GetAsync("v2/faction/rankedwars", ct);

        List<JsonElement> wars;
        try
        {
            wars = json.GetProperty("rankedwars").EnumerateArray().ToList();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            throw new TornApiException("Unexpected response from faction/rankedwars (no rankedwars array).", ex);
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var running = wars
            .Where(w => (ReadLong(w, "start") ?? long.MaxValue) <= now
                        && (ReadLong(w, "end") is not long end || end <= 0 || end > now))
            .OrderByDescending(w => ReadLong(w, "start") ?? 0)
            .ToList();

        if (running.Count == 0)
            throw new TornApiException("No ranked war is running right now.");

        var war = running[0];
        long start = ReadLong(war, "start") ?? throw new TornApiException("Ranked war has no start time.");
        return new WarWindow(ReadLong(war, "id"), start, now);
    }

    /// <summary>
    /// GET v2/faction/rankedwars: every ranked war with the names of both factions.
    /// A war with no end time (or End = 0) is one that hasn't finished.
    /// </summary>
    public async Task<List<RankedWarInfo>> GetRankedWarsAsync(CancellationToken ct)
    {
        var json = await GetAsync("v2/faction/rankedwars", ct);

        if (json.ValueKind != JsonValueKind.Object ||
            !json.TryGetProperty("rankedwars", out var items) ||
            items.ValueKind != JsonValueKind.Array)
            throw new TornApiException("Unexpected response from faction/rankedwars (no rankedwars array).");

        var wars = new List<RankedWarInfo>();
        foreach (var war in items.EnumerateArray())
        {
            long? id = ReadLong(war, "id");
            long? start = ReadLong(war, "start");
            if (id is null || start is null) continue;

            wars.Add(new RankedWarInfo(id.Value, start.Value, ReadLong(war, "end") ?? 0, ReadWarFactions(war)));
        }
        return wars;
    }

    // Accepts the factions as an array of objects with an id, or as an object keyed by faction id.
    private static List<RankedWarFaction> ReadWarFactions(JsonElement war)
    {
        var result = new List<RankedWarFaction>();
        if (war.ValueKind != JsonValueKind.Object || !war.TryGetProperty("factions", out var factions))
            return result;

        if (factions.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in factions.EnumerateArray())
            {
                if (ReadLong(f, "id") is long id)
                    result.Add(new RankedWarFaction(id, ReadTextProperty(f, "name")));
            }
        }
        else if (factions.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in factions.EnumerateObject())
            {
                long? keyAsId = long.TryParse(prop.Name, out var parsed) ? parsed : null;
                if ((ReadLong(prop.Value, "id") ?? keyAsId) is long id)
                    result.Add(new RankedWarFaction(id, ReadTextProperty(prop.Value, "name")));
            }
        }

        return result;
    }

    private static string ReadTextProperty(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object &&
        e.TryGetProperty(name, out var v) &&
        v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    /// <summary>GET v2/faction/attacks for the window, following the paging links until done.</summary>
    public async Task<List<Attack>> GetAttacksAsync(long from, long to, CancellationToken ct)
    {
        var attacks = new Dictionary<long, Attack>();
        string? next = $"v2/faction/attacks?limit=100&sort=asc&from={from}&to={to}";

        while (next is not null)
        {
            var page = await GetAsync(next, ct);
            int before = attacks.Count;

            if (!page.TryGetProperty("attacks", out var items) || items.ValueKind != JsonValueKind.Array)
                throw new TornApiException("Unexpected response from faction/attacks (no attacks array).");

            foreach (var item in items.EnumerateArray())
            {
                var attack = AttackParser.Parse(item);
                attacks[attack.Id] = attack;
            }

            // Stop when there is no next link, or when a page added nothing new (avoids endless loops).
            next = null;
            if (attacks.Count > before &&
                page.TryGetProperty("_metadata", out var meta) &&
                meta.TryGetProperty("links", out var links) &&
                links.TryGetProperty("next", out var link) &&
                link.ValueKind == JsonValueKind.String)
            {
                next = ToRelative(link.GetString());
            }
        }

        return attacks.Values.ToList();
    }

    /// <summary>
    /// GET any Torn address, such as "v2/user/1/bounties" or "user/1?selections=discord", and return the JSON.
    /// Retries twice when Torn says we are going too fast (HTTP 429 or error code 5); with a key pool each
    /// attempt takes another key and the one Torn complained about rests for a minute.
    /// </summary>
    public async Task<JsonElement> GetAsync(string pathAndQuery, CancellationToken ct)
    {
        string sep = pathAndQuery.Contains('?') ? "&" : "?";

        for (int attempt = 0; ; attempt++)
        {
            string key = _pool is not null ? await _pool.AcquireAsync(ct) : _key!;
            string url = $"{BaseUrl}{pathAndQuery}{sep}key={Uri.EscapeDataString(key)}";

            using var response = await _http.GetAsync(url, ct);
            string body = await response.Content.ReadAsStringAsync(ct);

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(body);
            }
            catch (JsonException ex)
            {
                if ((int)response.StatusCode == 429 && attempt < 2)
                {
                    await TooFastAsync(key, 10, ct);
                    continue;
                }
                throw new TornApiException($"Torn API returned non-JSON (HTTP {(int)response.StatusCode}).", ex);
            }

            using (doc)
            {
                var root = doc.RootElement;

                // Torn often reports errors with HTTP 200, so check the body first.
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error))
                {
                    int code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var c) && c.TryGetInt32(out int parsed) ? parsed : 0;
                    if (code == 5 && attempt < 2)
                    {
                        await TooFastAsync(key, 15, ct);
                        continue;
                    }
                    throw new TornApiException($"Torn API error: {error}");
                }

                if ((int)response.StatusCode == 429 && attempt < 2)
                {
                    await TooFastAsync(key, 10, ct);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new TornApiException($"Torn API returned HTTP {(int)response.StatusCode}.");

                return root.Clone();
            }
        }
    }

    // With a pool, rest that key and let the next attempt use another. With one key, all we can do is wait.
    private async Task TooFastAsync(string key, int waitSeconds, CancellationToken ct)
    {
        if (_pool is not null) _pool.Cooldown(key);
        else await Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct);
    }

    // The "next" link can be absolute and may carry a key; turn it into a path+query without the key.
    private static string? ToRelative(string? link)
    {
        if (string.IsNullOrEmpty(link)) return null;

        string path = Uri.TryCreate(link, UriKind.Absolute, out var uri)
            ? uri.PathAndQuery
            : link;
        path = path.TrimStart('/');
        path = Regex.Replace(path, @"([?&])key=[^&]*&?", "$1").TrimEnd('?', '&');
        return path;
    }

    private static long? ReadLong(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object &&
        e.TryGetProperty(name, out var v) &&
        v.ValueKind == JsonValueKind.Number
            ? v.GetInt64()
            : null;
}
