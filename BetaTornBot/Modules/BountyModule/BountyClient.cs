using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BetaTornBot.Shared;

namespace BountyService;

/// <summary>A player and whether they are in hospital.</summary>
/// <param name="Until">When their current status ends (unix seconds). Only meaningful in hospital.</param>
public sealed record BountyPlayer(long Id, string Name, string State, long Until)
{
    public bool IsInHospital => string.Equals(State, "Hospital", StringComparison.OrdinalIgnoreCase);
}

/// <param name="Reward">The reward per claim, in dollars.</param>
/// <param name="Quantity">How many times the bounty can be claimed.</param>
/// <param name="ValidUntil">When the bounty expires (unix seconds), or 0 if Torn didn't say.</param>
public sealed record PlayerBounty(long Reward, int Quantity, long ValidUntil);

/// <summary>The two Torn calls /bountyme needs. The response shapes are read leniently.</summary>
internal sealed class BountyClient
{
    private readonly TornApiClient _api;

    /// <summary>Uses the public key pool, so /bountyme never touches the admin key.</summary>
    public BountyClient(HttpClient http, TornKeyPool keys)
    {
        _api = new TornApiClient(http, keys);
    }

    /// <summary>
    /// The Torn id behind a Discord user, using Torn's discord lookup (it only works if the person linked
    /// Discord on Torn). Torn takes either a Discord id or a Torn id in the path and answers with both.
    /// </summary>
    /// <exception cref="TornApiException">Torn has no Torn account linked to that Discord user.</exception>
    public async Task<long> ResolveTornIdAsync(ulong discordId, CancellationToken ct)
    {
        var root = await _api.GetAsync($"user/{discordId}?selections=discord", ct);

        if (root.TryGetProperty("discord", out var discord) && discord.ValueKind == JsonValueKind.Object
            && discord.TryGetProperty("userID", out var user))
        {
            // Torn has sent this as a number and as text, and as an empty text when nobody is linked.
            if (user.ValueKind == JsonValueKind.Number && user.TryGetInt64(out long number) && number > 0)
                return number;
            if (user.ValueKind == JsonValueKind.String && long.TryParse(user.GetString(), out long parsed) && parsed > 0)
                return parsed;
        }

        throw new TornApiException("No Torn account is linked to your Discord account.");
    }

    /// <summary>A player's name and status.</summary>
    public async Task<BountyPlayer> GetPlayerAsync(long tornId, CancellationToken ct)
    {
        var root = await _api.GetAsync($"v2/user/{tornId}/basic?striptags=true", ct);

        // The player is under "profile" (or "basic") in v2; fall back to the top level.
        var player = root.TryGetProperty("profile", out var p) ? p
                   : root.TryGetProperty("basic", out var b) ? b
                   : root;

        if (!player.TryGetProperty("id", out var id) || !id.TryGetInt64(out long playerId))
            throw new TornApiException("Torn returned no player for that id.");

        string state = "";
        long until = 0;
        if (player.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object)
        {
            state = Text(status, "state");
            if (status.TryGetProperty("until", out var u) && u.ValueKind == JsonValueKind.Number && u.TryGetInt64(out long parsed))
                until = parsed;
        }

        return new BountyPlayer(playerId, Text(player, "name"), state, until);
    }

    /// <summary>The bounties currently placed on a player.</summary>
    public async Task<List<PlayerBounty>> GetBountiesAsync(long tornId, CancellationToken ct)
    {
        var root = await _api.GetAsync($"v2/user/{tornId}/bounties", ct);

        var bounties = new List<PlayerBounty>();
        if (!root.TryGetProperty("bounties", out var list) || list.ValueKind != JsonValueKind.Array)
            return bounties;

        foreach (var item in list.EnumerateArray())
        {
            long reward = Number(item, "reward");
            int quantity = (int)Math.Max(1, Number(item, "quantity"));
            long validUntil = Number(item, "valid_until");
            bounties.Add(new PlayerBounty(reward, quantity, validUntil));
        }
        return bounties;
    }

    private static long Number(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Number) return 0;
        if (value.TryGetInt64(out long l)) return l;
        return value.TryGetDouble(out double d) ? (long)Math.Round(d) : 0;
    }

    private static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
