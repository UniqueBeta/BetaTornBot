using System;
using System.Linq;
using System.Threading.Tasks;
using Discord;
using Discord.Interactions;
using EnemyTracker;

namespace BetaTornBot.Modules.EnemyTrackerModule
{
    /// <summary>Slash commands for listening to enemy faction members.</summary>
    public class EnemyTrackerCommands : InteractionModuleBase<SocketInteractionContext>
    {
        private readonly EnemyListenStore _store = new();

        [SlashCommand("listen-enemy", "Ping me in this channel when an enemy leaves hospital, gets out early or flies out")]
        public async Task Listen(
            [Summary("enemy", "Start typing a name to pick an enemy")]
            [Autocomplete(typeof(EnemyAutocomplete))] string enemy,
            [Summary("until", "Optional end: a length (2h, 90m) or a UTC time (18:30). Default: until the war ends")]
            string? until = null)
        {
            await DeferAsync(ephemeral: true);

            var member = ResolveEnemy(enemy);
            if (member is null)
            {
                await FollowupAsync("I couldn't find that enemy. Pick one from the list that appears while you type. " +
                                    "The list is only filled while a ranked war is running.");
                return;
            }

            // Without an end time the listen lasts until the war is over.
            long? expiresAt = null;
            if (!string.IsNullOrWhiteSpace(until))
            {
                if (!ListenEndTime.TryParse(until, DateTimeOffset.UtcNow, out var end, out string error))
                {
                    await FollowupAsync(error);
                    return;
                }
                expiresAt = end.ToUnixTimeSeconds();
            }

            string lasts = Lasts(expiresAt);

            // Alerts go to the channel this command was used in, unless one fixed channel is set.
            ulong channelId = EnemyTrackerSettings.AlertChannelId ?? Context.Channel.Id;

            bool added = _store.Add(Context.User.Id, member.Id, member.Name, EnemyDirectory.WarId, expiresAt, channelId);
            await FollowupAsync(added
                ? $"Listening to **{member.Name}** [{member.Id}], {lasts}. I'll ping you in <#{channelId}>."
                : $"You were already listening to **{member.Name}** [{member.Id}]. Now it lasts {lasts}, in <#{channelId}>.");
        }

        [SlashCommand("unlisten-enemy", "Stop getting messages about an enemy")]
        public async Task Unlisten(
            [Summary("enemy", "The enemy you are listening to")]
            [Autocomplete(typeof(MyListensAutocomplete))] string enemy)
        {
            if (!long.TryParse(enemy, out long enemyId))
            {
                await RespondAsync("Pick one of the enemies from the list.", ephemeral: true);
                return;
            }

            bool removed = _store.Remove(Context.User.Id, enemyId);
            await RespondAsync(removed ? "Stopped listening." : "You weren't listening to that enemy.", ephemeral: true);
        }

        [SlashCommand("listening", "Shows the enemies you are listening to")]
        public async Task Listening()
        {
            var mine = _store.ForUser(Context.User.Id);
            string text = mine.Count == 0
                ? "You aren't listening to anyone. Use /listen-enemy."
                : "You're listening to:\n" + string.Join("\n", mine.Select(l => $"- {l.EnemyName} [{l.EnemyId}], {Lasts(l.ExpiresAt)}"));

            await RespondAsync(text, ephemeral: true);
        }

        /// <summary>
        /// Posts a message in a channel, pinging users but never @everyone or roles. Pass this to
        /// <see cref="EnemyTrackerService"/> at startup.
        /// </summary>
        public static async Task SendToChannelAsync(IDiscordClient client, ulong channelId, string text)
        {
            if (await client.GetChannelAsync(channelId) is not IMessageChannel channel) return;
            await channel.SendMessageAsync(text, allowedMentions: new AllowedMentions(AllowedMentionTypes.Users));
        }

        // "until the war ends", or the end time shown in each reader's own time zone.
        private static string Lasts(long? expiresAt) =>
            expiresAt is null ? "until the war ends" : $"until <t:{expiresAt}:f>";

        // The pick list sends the player id as the value; typing a name and pressing enter without picking also works.
        private static EnemyMember? ResolveEnemy(string text)
        {
            if (long.TryParse(text, out long id))
                return EnemyDirectory.Find(id);

            return EnemyDirectory.Members.FirstOrDefault(
                m => string.Equals(m.Name, text.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The pick list for /listen-enemy: enemy members, filtered by what has been typed.</summary>
    public sealed class EnemyAutocomplete : AutocompleteHandler
    {
        public override Task<AutocompletionResult> GenerateSuggestionsAsync(
            IInteractionContext context,
            IAutocompleteInteraction autocompleteInteraction,
            IParameterInfo parameter,
            IServiceProvider services)
        {
            string typed = autocompleteInteraction.Data.Current.Value?.ToString() ?? "";

            var suggestions = EnemyDirectory.Search(typed)
                .Select(m => new AutocompleteResult(Label(m), m.Id.ToString()));

            return Task.FromResult(AutocompletionResult.FromSuccess(suggestions));
        }

        private static string Label(EnemyMember m)
        {
            long left = m.Until - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string status = m.IsInHospital && left > 0 ? $"hospital {left / 60}m {left % 60}s" : m.State;
            string label = $"{m.Name} [{m.Id}] - {status}";
            return label.Length <= 100 ? label : label[..100];     // Discord's limit
        }
    }

    /// <summary>The pick list for /unlisten-enemy: only the enemies this person listens to.</summary>
    public sealed class MyListensAutocomplete : AutocompleteHandler
    {
        public override Task<AutocompletionResult> GenerateSuggestionsAsync(
            IInteractionContext context,
            IAutocompleteInteraction autocompleteInteraction,
            IParameterInfo parameter,
            IServiceProvider services)
        {
            string typed = autocompleteInteraction.Data.Current.Value?.ToString() ?? "";

            var suggestions = new EnemyListenStore().ForUser(context.User.Id)
                .Where(l => typed.Length == 0 || l.EnemyName.Contains(typed, StringComparison.OrdinalIgnoreCase))
                .Take(25)
                .Select(l => new AutocompleteResult($"{l.EnemyName} [{l.EnemyId}]", l.EnemyId.ToString()));

            return Task.FromResult(AutocompletionResult.FromSuccess(suggestions));
        }
    }
}
