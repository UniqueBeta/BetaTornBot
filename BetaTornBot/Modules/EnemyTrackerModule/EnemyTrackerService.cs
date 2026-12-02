using BetaTornBot.Shared;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace EnemyTracker;

/// <summary>
/// Watches the enemies people listen to and posts a message in a channel, pinging the listeners, when one is
/// about to leave hospital, got out early or flew out of Torn. Create it once at startup with a way to post
/// in a Discord channel, then call <see cref="Start"/>.
/// </summary>
public sealed class EnemyTrackerService : IDisposable
{
    private readonly EnemyClient _client;
    private readonly EnemyListenStore _store;
    private readonly Func<ulong, string, Task> _sendToChannel;
    private readonly EnemyStatusTracker _tracker = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    /// <param name="apiKey">Torn API key with faction access, only used to find our faction and its war. The enemy's members are read with the public key pool.</param>
    /// <param name="sendToChannel">Posts a message in a Discord channel: (channel id, text).</param>
    public EnemyTrackerService(
        string apiKey,
        Func<ulong, string, Task> sendToChannel,
        string databasePath = EnemyTrackerSettings.DefaultDatabasePath)
    {
        _client = new EnemyClient(new HttpClient(), apiKey, TornKeyPool.Public);
        _store = new EnemyListenStore(databasePath);
        _sendToChannel = sendToChannel;
    }

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    /// <summary>
    /// The watch loop. Runs until <paramref name="ct"/> is cancelled. A hosted service awaits this;
    /// <see cref="Start"/> is the same thing for code without a host.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool anyoneListening = false;

            try
            {
                anyoneListening = await TickAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // A failed look (Torn hiccup, network) must never stop the loop.
                Console.WriteLine($"[enemy-tracker] {ex.Message}");
            }

            try
            {
                await Task.Delay(anyoneListening ? EnemyTrackerSettings.PollInterval : EnemyTrackerSettings.IdleInterval, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // One look at the enemy faction. Returns true if anybody is listening to somebody.
    private async Task<bool> TickAsync(CancellationToken ct)
    {
        var snapshot = await _client.GetEnemySnapshotAsync(ct);
        EnemyDirectory.Update(snapshot);             // keeps the pick list in Discord fresh
        var enemies = snapshot.Members;

        // Listens end with their own end time, or when the war they were made in is over.
        _store.DeleteExpired(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        _store.DeleteFromEndedWars(snapshot.WarId);

        var listens = _store.All();
        _tracker.KeepOnly(listens.Select(l => l.EnemyId).ToHashSet());
        if (listens.Count == 0) return false;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var byEnemy = listens.ToLookup(l => l.EnemyId);

        foreach (var enemy in enemies.Where(e => byEnemy.Contains(e.Id)))
        {
            var found = _tracker.Observe(enemy, now);
            if (found is null) continue;

            await AnnounceAsync(byEnemy[enemy.Id].ToList(), EnemyMessages.For(found));
        }

        return true;
    }

    // One message per channel, pinging everyone who listens to this enemy in that channel.
    // Listens saved before alerts went to channels have no channel and are skipped (unless a fixed channel is set).
    private async Task AnnounceAsync(IReadOnlyList<EnemyListen> listeners, string text)
    {
        var byChannel = listeners
            .Select(l => (Channel: EnemyTrackerSettings.AlertChannelId ?? l.ChannelId, l.UserId))
            .Where(x => x.Channel is not null)
            .GroupBy(x => x.Channel!.Value, x => x.UserId);

        foreach (var channel in byChannel)
        {
            foreach (var people in channel.Distinct().Chunk(EnemyTrackerSettings.MaxPingsPerMessage))
            {
                string pings = string.Join(" ", people.Select(id => $"<@{id}>"));
                await SendAsync(channel.Key, $"{pings}\n{text}");
            }
        }
    }

    private async Task SendAsync(ulong channelId, string text)
    {
        try
        {
            await _sendToChannel(channelId, text);
        }
        catch (Exception ex)
        {
            // Most likely the bot can't post in that channel. Don't let that block the other channels.
            Console.WriteLine($"[enemy-tracker] Couldn't post in channel {channelId}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}

/// <summary>The texts that are sent. Change the wording here.</summary>
internal static class EnemyMessages
{
    public static string For(EnemyEvent e)
    {
        // The name is the link to their profile. <...> around the address stops Discord adding a preview.
        string profile = $"https://www.torn.com/profiles.php?XID={e.Member.Id}";
        string name = $"[**{Escape(e.Member.Name)}**](<{profile}>) [{e.Member.Id}]";
        string attack = $"<https://www.torn.com/loader.php?sid=attack&user2ID={e.Member.Id}>";

        return e.Kind switch
        {
            EnemyEventKind.LeavingHospitalSoon =>
                $"⏰ {name} leaves hospital in about {Math.Max(0, e.Seconds)} seconds.\n{attack}",

            EnemyEventKind.LeftHospitalEarly =>
                $"💊 {name} left hospital early, {Duration(e.Seconds)} before their timer ran out " +
                $"(a medical item, or a revive).\n{attack}",

            EnemyEventKind.FlewOutOfTorn =>
                $"✈️ {name} flew out of Torn" +
                (e.Member.Destination.Length > 0 ? $" to {e.Member.Destination}" : "") +
                (e.Seconds > 0 ? $", landing <t:{DateTimeOffset.UtcNow.ToUnixTimeSeconds() + e.Seconds}:R>." : "."),

            EnemyEventKind.LandingInTornSoon =>
                $"🛬 {name} lands back in Torn in about {Math.Max(0, e.Seconds)} seconds" +
                (e.Member.Origin.Length > 0 ? $" (from {e.Member.Origin})" : "") + $".\n{attack}",

            _ => name,
        };
    }

    // Names like Babcia_Jaga would turn into italics, and brackets would break the link.
    private static string Escape(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\\' or '_' or '*' or '~' or '`' or '[' or ']' or '|' or '>')
                sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    // 3:12, like the timers in Torn.
    private static string Duration(long seconds) => $"{seconds / 60}:{seconds % 60:D2}";
}
