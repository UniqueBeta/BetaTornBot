using BetaTornBot.Modules.EnemyTrackerModule;
using Discord;
using Discord.WebSocket;
using EnemyTracker;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetaTornBot.Services;

/// <summary>Runs the enemy tracker for as long as the bot runs, posting its alerts through the Discord client.</summary>
public sealed class EnemyTrackerHostedService : BackgroundService
{
    private readonly DiscordSocketClient _client;
    private readonly ILogger<EnemyTrackerHostedService> _logger;

    public EnemyTrackerHostedService(DiscordSocketClient client, ILogger<EnemyTrackerHostedService> logger)
    {
        _client = client;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? apiKey = Environment.GetEnvironmentVariable("ADMIN_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogError("ADMIN_KEY is missing, so the enemy tracker is off.");
            return;
        }

        // Alerts are posted through the Discord client, so wait until it is connected.
        while (_client.ConnectionState != ConnectionState.Connected)
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);

        _logger.LogInformation("Enemy tracker started.");

        using var tracker = new EnemyTrackerService(
            apiKey,
            (channelId, text) => EnemyTrackerCommands.SendToChannelAsync(_client, channelId, text));

        await tracker.RunAsync(stoppingToken);
    }
}
