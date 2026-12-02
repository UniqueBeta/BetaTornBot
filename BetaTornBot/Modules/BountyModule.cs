using System;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using BetaTornBot.Shared;
using BountyService;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using EnemyTracker;

namespace BetaTornBot.Modules.BountyModule
{
    /// <summary>
    /// /bountyme: checks whether you would leave hospital before the time you want, and if so asks the
    /// channel for a bounty and an attack, with one button for each. Whoever clicks a button takes that job.
    /// </summary>
    public class BountyCommands : InteractionModuleBase<SocketInteractionContext>
    {
        private static readonly HttpClient Http = new();

        private readonly BountyStore _store = new();

        [SlashCommand("bountyme", "Get help staying in hospital until a time you choose")]
        public async Task BountyMe(
            [Summary("end-time", "A length (6h, 90m) or a UTC time (18:30, 2026-12-01 18:30)")] string endTime,
            [Summary("torn-id", "Only needed if your Discord isn't linked on Torn")] long tornId = 0)
        {
            // Only the person asking sees the answers. The request for help is posted for everyone further down.
            await DeferAsync(ephemeral: true);

            try
            {
                var now = DateTimeOffset.UtcNow;
                if (!ListenEndTime.TryParse(endTime, now, out var end, out string error))
                {
                    await FollowupAsync(error);
                    return;
                }

                long nowUnix = now.ToUnixTimeSeconds();
                long wantedEnd = end.ToUnixTimeSeconds();

                // 1. Who is asking, and when do they leave hospital?
                var client = new BountyClient(Http, TornKeyPool.Public);
                long playerId = tornId > 0 ? tornId : await client.ResolveTornIdAsync(Context.User.Id, default);
                var player = await client.GetPlayerAsync(playerId, default);

                long hospitalEnd = BountyAssessor.HospitalEnd(player, nowUnix);

                // 2. The hospital time alone is enough: no need to look at bounties.
                if (hospitalEnd >= wantedEnd)
                {
                    await FollowupAsync($"You're covered. You stay in hospital until <t:{hospitalEnd}:f>, " +
                                        $"which is after <t:{wantedEnd}:f>.");
                    return;
                }

                // 3. Add the time the bounties on them are expected to add.
                var bounties = await client.GetBountiesAsync(player.Id, default);
                int count = BountyAssessor.CountQualifying(bounties, nowUnix);
                var assessment = BountyAssessor.Assess(hospitalEnd, count, wantedEnd);

                if (assessment.IsCovered)
                {
                    await FollowupAsync(
                        $"You're covered. Hospital ends <t:{hospitalEnd}:f> and {count} bounties " +
                        $"(+{count * BountySettings.HoursPerBounty}h) keep you in until about <t:{assessment.ExpectedOut}:f>, " +
                        $"after <t:{wantedEnd}:f>.");
                    return;
                }

                // 4. Still out too early: ask the channel for help.
                long id = _store.Create(Context.User.Id, player.Id, player.Name, assessment);
                var request = _store.Get(id)!;

                var posted = await Context.Channel.SendMessageAsync(
                    BountyMessage.Content(request),
                    components: BountyMessage.Buttons(request),
                    allowedMentions: AllowedMentions.None);
                _store.SetMessage(id, Context.Channel.Id, posted.Id);

                await FollowupAsync("Posted in this channel. Use /endearly if you no longer need it.");
            }
            catch (TornApiException ex)
            {
                await FollowupAsync(ex.Message);
            }
            catch (HttpRequestException)
            {
                await FollowupAsync("Couldn't reach Torn. Try again in a moment.");
            }
        }

        // The buttons are called bounty:<request id>:<bounty or attack>.
        [ComponentInteraction("bounty:*:*")]
        public async Task Take(string requestId, string job)
        {
            if (!long.TryParse(requestId, out long id) || job is not ("bounty" or "attack"))
            {
                await RespondAsync("That button isn't valid.", ephemeral: true);
                return;
            }

            if (_store.Get(id) is null)
            {
                await RespondAsync("This request is too old to use.", ephemeral: true);
                return;
            }

            string name = (Context.User as IGuildUser)?.DisplayName ?? Context.User.GlobalName ?? Context.User.Username;
            bool gotIt = _store.TryClaim(id, job, Context.User.Id, name);
            var request = _store.Get(id)!;

            // Both buttons go grey and the message shows who took it. This is also right when someone
            // else clicked a moment before.
            await ((SocketMessageComponent)Context.Interaction).UpdateAsync(message =>
            {
                message.Content = BountyMessage.Content(request);
                message.Components = BountyMessage.Buttons(request);
            });

            string reply = gotIt ? BountyMessage.Instructions(request, job)
                : request.Ended ? "The requester no longer needs this."
                : "Someone else took that one a moment before you.";
            await FollowupAsync(reply, ephemeral: true);
        }

        [SlashCommand("endearly", "Cancel your open /bountyme requests, you no longer need the help")]
        public async Task EndEarly()
        {
            await DeferAsync(ephemeral: true);

            var ended = _store.EndAll(Context.User.Id);
            if (ended.Count == 0)
            {
                await FollowupAsync("You have no running requests.");
                return;
            }

            // Update each posted message: buttons off, text says it ended.
            foreach (var request in ended)
            {
                await BountyMessage.RefreshAsync(Context.Client, request with { CloseReason = "ended" });

                // Tell whoever took it, so they don't spend money on it.
                if (request.TakenBy is not null && request.MessageId != 0)
                {
                    try
                    {
                        if (await Context.Client.GetChannelAsync(request.ChannelId) is IMessageChannel c)
                            await c.SendMessageAsync(
                                $"<@{request.TakenBy}> {Context.User.Mention} no longer needs the {request.TakenJob} on {request.TornName}.",
                                allowedMentions: new AllowedMentions { UserIds = { request.TakenBy.Value } });
                    }
                    catch (Exception) { }
                }
            }

            await FollowupAsync(ended.Count == 1 ? "Your request has been ended." : $"{ended.Count} requests have been ended.");
        }
    }

    /// <summary>The texts and buttons of a request. Change the wording here.</summary>
    internal static class BountyMessage
    {
        public static string Content(BountyRequest r)
        {
            string profile = $"https://www.torn.com/profiles.php?XID={r.TornId}";
            long shortBy = Math.Max(0, r.WantedEnd - r.ExpectedOut);

            var sb = new StringBuilder();
            sb.AppendLine($"[**{Escape(r.TornName)}**](<{profile}>) [{r.TornId}] (<@{r.DiscordUserId}>) wants to stay in hospital until <t:{r.WantedEnd}:f>.");
            sb.AppendLine($"Hospital ends <t:{r.HospitalEnd}:R>. {r.BountyCount} bounties count (+{r.BountyCount * BountySettings.HoursPerBounty}h), " +
                          $"so they are expected out <t:{r.ExpectedOut}:R>, {Duration(shortBy)} too early.");
            sb.AppendLine();
            if (r.CloseReason is not null) sb.Append(CloseText(r));
            else if (r.TakenBy is not null) sb.Append($"**Taken by {Escape(r.TakenByName ?? "someone")}** ({(r.TakenJob == "bounty" ? "bounty" : "attack")})");
            else sb.Append("Open: press a button to take it.");
            return sb.ToString();
        }

        private static string CloseText(BountyRequest r) => r.CloseReason switch
        {
            "covered" => $"**Covered.** They are now expected to stay in until <t:{r.ExpectedOut}:f>, so no help is needed.",
            "expired" => "**Expired.** The end time has passed.",
            _ => "**Ended by the requester.**",
        };

        /// <summary>Edits the posted message to match the request. Does nothing if the message is gone.</summary>
        public static async Task RefreshAsync(IDiscordClient client, BountyRequest r)
        {
            if (r.MessageId == 0) return;
            try
            {
                if (await client.GetChannelAsync(r.ChannelId) is IMessageChannel channel &&
                    await channel.GetMessageAsync(r.MessageId) is IUserMessage message)
                {
                    await message.ModifyAsync(m =>
                    {
                        m.Content = Content(r);
                        m.Components = Buttons(r);
                    });
                }
            }
            catch (Exception)
            {
                // The message was deleted or the bot can't see the channel any more.
            }
        }

        // One claim covers the whole request, so both buttons go grey together. The one that was pressed says who took it.
        public static MessageComponent Buttons(BountyRequest r)
        {
            bool done = !r.IsOpen;
            string bounty = r.TakenJob == "bounty" ? Taken(r.TakenByName) : "Place bounty";
            string attack = r.TakenJob == "attack" ? Taken(r.TakenByName) : "Attack";
            return new ComponentBuilder()
                .WithButton(bounty, $"bounty:{r.Id}:bounty", done ? ButtonStyle.Secondary : ButtonStyle.Danger, disabled: done)
                .WithButton(attack, $"bounty:{r.Id}:attack", done ? ButtonStyle.Secondary : ButtonStyle.Primary, disabled: done)
                .Build();
        }

        // Only the person who clicked sees this, because a button can't open a link by itself.
        public static string Instructions(BountyRequest r, string job) =>
            (job == "bounty"
                ? $"Place a bounty of at least ${BountySettings.MinReward:N0} here: <https://www.torn.com/bounties.php?p=add&XID={r.TornId}>"
                : $"Attack them here: <https://www.torn.com/loader.php?sid=attack&user2ID={r.TornId}>")
            + $"\nIt is checked {BountySettings.ClaimCheckDelay.TotalSeconds:0} seconds from now. If it isn't done, it goes back to the channel.";

        private static string Taken(string? name)
        {
            string label = $"Taken by {name ?? "someone"}";
            return label.Length <= 80 ? label : label[..80];     // Discord's limit
        }

        // 2h 14m
        private static string Duration(long seconds) =>
            seconds >= 3600 ? $"{seconds / 3600}h {seconds % 3600 / 60}m" : $"{seconds / 60}m";

        // Names like Babcia_Jaga would turn into italics, and brackets would break the link.
        private static string Escape(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c is '\\' or '_' or '*' or '~' or '`' or '[' or ']' or '|' or '>')
                    sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
