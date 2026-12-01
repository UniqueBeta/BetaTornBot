using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BetaTornBot.Modules.BountyModule;
using BetaTornBot.Shared;
using BountyService;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetaTornBot.Services;

/// <summary>
/// Rechecks running /bountyme requests for as long as the bot runs, and edits their messages when something
/// changed: a bounty was placed or claimed, the hospital time grew, or the end time passed.
/// </summary>
public sealed class BountyHostedService : BackgroundService
{
    private readonly DiscordSocketClient _client;
    private readonly ILogger<BountyHostedService> _logger;

    public BountyHostedService(DiscordSocketClient client, ILogger<BountyHostedService> logger)
    {
        _client = client;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Messages are edited through the Discord client, so wait until it is connected.
        while (_client.ConnectionState != ConnectionState.Connected)
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);

        _logger.LogInformation("Bounty watcher started.");

        var watcher = new BountyWatcher(
            new BountyStore(),
            new BountyClient(new HttpClient(), TornKeyPool.Public),
            OnChangedAsync);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await watcher.CheckAllAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Bounty check failed. Trying again next round.");
            }

            try
            {
                await Task.Delay(BountySettings.CheckInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task OnChangedAsync(BountyRequest request)
    {
        await BountyMessage.RefreshAsync(_client, request);

        // Someone already took it and it is no longer needed: tell them, so they don't spend money on it.
        if (request.CloseReason == "covered" && request.TakenBy is not null && request.MessageId != 0)
        {
            try
            {
                if (await _client.GetChannelAsync(request.ChannelId) is IMessageChannel channel)
                {
                    await channel.SendMessageAsync(
                        $"<@{request.TakenBy}> {request.TornName} is now covered, so the {request.TakenJob} is no longer needed.",
                        allowedMentions: new AllowedMentions { UserIds = { request.TakenBy.Value } });
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't tell the person who took bounty request {Id}.", request.Id);
            }
        }
    }
}
