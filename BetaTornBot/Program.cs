using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using BetaTornBot.Services;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSingleton(new DiscordSocketClient(
    new DiscordSocketConfig
    {
        GatewayIntents = GatewayIntents.Guilds
    }));

builder.Services.AddSingleton(sp =>
    new InteractionService(
        sp.GetRequiredService<DiscordSocketClient>()));

builder.Services.AddHostedService<DiscordBotService>();
builder.Services.AddHostedService<EnemyTrackerHostedService>();

var host = builder.Build();

await host.RunAsync();