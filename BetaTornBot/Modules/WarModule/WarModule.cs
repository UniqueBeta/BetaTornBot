using BetaTornBot.Modules.WarModule.WarCalcs.UpcomingTargets;
using BetaTornBot.Modules.WarModule.WarCalcs.WarPerformance;
using BetaTornBot.Shared;
using BetaTornBot.Shared.Formatting;
using Discord.Interactions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WarPay;
namespace BetaTornBot.Modules.WarModule
{
    public enum CommandTarget
    {
        Discord,
        Html
    }

    public class WarPayModule : InteractionModuleBase<SocketInteractionContext>
    {
        private readonly string ApiKey = Environment.GetEnvironmentVariable("ADMIN_KEY")!;
        private static readonly HttpClient SharedHttp = new();

        [SlashCommand("warpay", "Gets the warpay formatted for discord")]
        public async Task GetWarPay(
        [Summary("cache-value", "Total value of caches in billions. If you want to be more exact remember to use . DOT for decimals")] double totalCacheValue,
        [Summary("output-target", "Whether to output for html or discord")] CommandTarget target,
        [Summary("outside-hit-threshold", "How big the chain needs to be for outside hits to count")] int outsideChainThreshold = 50,
        [Summary("outside-hit-score", "Score given for an outside hit above threshold")] double outsideHitScore = 3,
        [Summary("bonus-hit-score", "score given for a bonus(10, 25, 50...)")] double bonusHitScore = 10,
        [Summary("faction-take", "Percentage of war pay that goes to the faction in percentage (20 = 20%)")] double factionTake = 20,
        [Summary("assist-window", "Number of seconds before the hit started (or 0 for only overlapping")] int assistWindowSeconds = 10,
        [Summary("hospital-bonus", "Score for a hit that hospitalized a fellow faction member (0 = off)")] double hospitalBonusScore = 0,
        [Summary("assist-score-fraction", "Fraction of the total score that goes to assists, or static value if above 1")] double assistScoreFraction = 0.5,
        [Summary("outside-chain-saving-hit-score", "Score for an outside hit saving chain")] double outsideChainSavingHitScore = 6,
        [Summary("saving-hit-second-threshold", "How many seconds remaining on chain for a hit to be saving")] int outsideChainSavingThreshold = 90,
        [Summary("max-score", "Cap on any one member's score (0 = no cap)")] double maxScore = 0)
        {
            // Discord only allows 3 seconds for the first reply, and fetching a war from Torn can take longer.
            // Acknowledge now, then send the table with FollowupAsync once it is ready.
            await DeferAsync();

            try
            {
                var result = await WarPayCalculator.CalculateWarPayAsync(
                    outsideChainThreshold,
                    outsideHitScore,
                    bonusHitScore,
                    ApiKey,
                    totalCacheValue,
                    factionTake,
                    assistWindowSeconds,
                    hospitalBonusScore,
                    assistScoreFraction,
                    outsideChainSavingHitScore,
                    outsideChainSavingThreshold,
                    maxScore
                    );

                if (target == CommandTarget.Discord)
                {
                    // One message normally; several if the table is too long for Discord's 2000 character limit.
                    foreach (var message in WarPayFormatter.ToDiscordMessages(result, "War Pay Results"))
                        await FollowupAsync(message);
                    return;
                }
                else
                {
                    var settings = new List<KeyValuePair<string, string>>
                    {
                        new("Total cache value", $"${(decimal)totalCacheValue * 1_000_000_000:N0}"),
                        new("Faction take", $"{factionTake}%"),
                        new("Bonus hit score", bonusHitScore.ToString()),
                        new("Outside hit score", outsideHitScore.ToString()),
                        new("Outside hit chain threshold", outsideChainThreshold.ToString()),
                        new("Outside chain saving hit score", outsideChainSavingHitScore.ToString()),
                        new("Saving hit seconds left", outsideChainSavingThreshold.ToString()),
                        new("Hospital bonus", hospitalBonusScore.ToString()),
                        new("Assist window (seconds)", assistWindowSeconds.ToString()),
                        new("Assist score fraction", assistScoreFraction.ToString()),
                        new("Max score per member", maxScore > 0 ? maxScore.ToString() : "none"),
                    };
                    var html = WarPayHtml.Build(result, (decimal)totalCacheValue * 1_000_000_000, (decimal)factionTake, true, settings: settings);
                    // The whole page as one text file, ready to copy and paste.
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(html)));
                    await FollowupWithFileAsync(stream, "war-pay.txt", "War pay HTML attached.");
                    return;
                }
            }
            catch (TornApiException ex)
            {
                await FollowupAsync($"Torn API error: {ex.Message}");
            }
            catch (ArgumentException ex)
            {
                await FollowupAsync($"Invalid input: {ex.Message}");
            }
        }

        //this still needs to be moved to its own formatter, i should make pete do that as a learning experience
        [SlashCommand("get-upcoming", "gets upcoming targets for war")]
        public async Task GetUpcomingWarTargets(
        [Summary("OutputTarget", "target destination for output")] CommandTarget target,
        [Summary("limit", "how many targets should be shown")] int limit = 10)
        {
            await DeferAsync();
            try
            {
                var service = new TornFactionService(new HttpClient(), Environment.GetEnvironmentVariable("PUBLIC_TORN_TOKEN"));

                var lines = target == CommandTarget.Discord
                    ? await service.GetEnemyMembersByTimeOkayAsDiscordMemberAsync()
                    : await service.GetEnemyMembersByTimeUntilOkAsHtmlAsync();

                foreach (var message in UpcomingTargetsFormatter.ToMessages(lines, limit))
                    await FollowupAsync(message);
            }
            catch (Exception ex)
            {
                await FollowupAsync("Beta fucked this up: " + ex.Message);
            }
        }



        [SlashCommand("wardefense", "How many times each of our members was hit by the enemy in the current war")]
        public async Task war_defense([Summary("warId", "Id if the war is not currently ongoing")] long? warId = null)
        {
            await RunDeferredAsync(async () =>
            {
                var result = await WarDefenseCalculator.CountTimesHitAsync(ApiKey, warId);

                foreach (var message in WarDefenseFormatter.ToDiscordMessages(result))
                    await FollowupAsync(message);
            });
        }

        [SlashCommand("enemy-respect-earned", "How many times our members were hit in the current war, and the respect the earned from it")]
        public async Task enemy_respect_earned([Summary("warId", "Id if the war is not currently ongoing")] long? warId = null)
        {
            await RunDeferredAsync(async () =>
            {
                var result = await WarDefenseCalculator.CountTimesHitWithRespectAsync(ApiKey, warId);

                foreach (var message in RespectEarnedFormatter.ToDiscordMessages(result))
                    await FollowupAsync(message);
            });
        }

        [SlashCommand("warperformance", "Per member: respect gained minus respect the enemy gained from hitting them, current war")]
        public async Task war_performance([Summary("warId", "Id if the war is not currently ongoing")] long? warId = null)
        {
            await RunDeferredAsync(async () =>
            {
                var result = await WarPerformanceCalculator.CalculatePerformanceAsync(ApiKey, warId);

                foreach (var message in WarPerformanceFormatter.ToDiscordMessages(result))
                    await FollowupAsync(message);
            });
        }

        [SlashCommand("formerwars", "Lists former wars as: TheirName vs OurName: war id")]
        public async Task former_wars(
        [Summary("count", "How many wars to list, newest first")] int count = 10)
        {
            await RunDeferredAsync(async () =>
            {
                var wars = await WarListCalculator.GetFormerWarsAsync(ApiKey, count);

                foreach (var message in FormerWarsFormatter.ToDiscordMessages(wars))
                    await FollowupAsync(message);
            });
        }


        [SlashCommand("final-payout", "Payout links from the last war pay calculation")]
        public async Task FinalPayout()
        {
            await RunDeferredAsync(async () =>
            {
                var result = WarPayCalculator.LoadLastResult();
                if (result is null)
                {
                    await FollowupAsync("No war pay has been calculated yet. Run /warpay first.");
                    return;
                }

                foreach (var message in FinalPayoutFormatter.ToDiscordMessages(result))
                    await FollowupAsync(message);
            });
        }

        // Discord only allows 3 seconds for a first reply and Torn can be slower than that, so every command
        // acknowledges first and then sends its result as a follow-up. Known failures become a short reply.
        private async Task RunDeferredAsync(Func<Task> work)
        {
            await DeferAsync();

            try
            {
                await work();
            }
            catch (TornApiException ex)
            {
                await FollowupAsync($"Torn API error: {ex.Message}");
            }
            catch (ArgumentException ex)
            {
                await FollowupAsync($"Invalid input: {ex.Message}");
            }
            catch (HttpRequestException)
            {
                await FollowupAsync("Couldn't reach Torn. Try again in a moment.");
            }
        }

    }
}
