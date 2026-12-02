using System;
using System.Threading.Tasks;
using Discord;
using Discord.Interactions;
using OcRequests;

namespace BetaTornBot.Modules.OcModule
{
    /// <summary>The note an admin can add when accepting or denying. Leaving it empty is fine.</summary>
    public class OcNoteModal : IModal
    {
        public string Title => "Add a note (optional)";

        [InputLabel("Note")]
        [ModalTextInput("note", TextInputStyle.Paragraph, "Shown to the requester", maxLength: 300)]
        [RequiredInput(false)]
        public string? Note { get; set; }
    }

    /// <summary>
    /// /request-oc: the requester sees "pending" in their channel, the admins get the request with Accept and Deny
    /// buttons in the admin channel, and the requester is pinged in their own channel with the answer.
    /// The admin channel comes from the OC_ADMIN_CHANNEL_ID environment variable. Nothing is checked or calculated.
    /// </summary>
    public class OcCommands : InteractionModuleBase<SocketInteractionContext>
    {
        private const string CrimesLink = "https://www.torn.com/factions.php?step=your#/tab=crimes";

        private readonly OcStore _store = new();

        [SlashCommand("request-oc", "Ask the admins to set you up for an organized crime")]
        public async Task RequestOc(
            [Summary("level", "Level of the OC, 0 to 10")][MinValue(0)][MaxValue(10)] int level)
        {
            if (!ulong.TryParse(Environment.GetEnvironmentVariable("OC_ADMIN_CHANNEL_ID"), out ulong adminChannelId)
                || await Context.Client.GetChannelAsync(adminChannelId) is not IMessageChannel adminChannel)
            {
                await RespondAsync("OC requests aren't set up yet: the admin channel is missing.", ephemeral: true);
                return;
            }

            long id = _store.Create(Context.User.Id, level, Context.Channel.Id);

            // 1. The requester's channel.
            await RespondAsync(OriginText(Context.User.Id, level, "Pending..."), allowedMentions: AllowedMentions.None);
            var origin = await GetOriginalResponseAsync();

            // 2. The admin channel, with the buttons.
            var buttons = new ComponentBuilder()
                .WithButton("Accept", $"oc:decide:accept:{id}", ButtonStyle.Success)
                .WithButton("Deny", $"oc:decide:deny:{id}", ButtonStyle.Danger)
                .Build();

            var admin = await adminChannel.SendMessageAsync(
                AdminText(Context.User.Id, level, Context.Channel.Id, null),
                components: buttons,
                allowedMentions: AllowedMentions.None);

            _store.SetMessages(id, origin.Id, adminChannelId, admin.Id);
        }

        // A button opens the note box, and the answer is sent when the box is submitted.
        [ComponentInteraction("oc:decide:*:*")]
        public async Task Decide(string action, string id)
        {
            await RespondWithModalAsync<OcNoteModal>($"oc:note:{action}:{id}");
        }

        [ModalInteraction("oc:note:*:*")]
        public async Task Answer(string action, string id, OcNoteModal modal)
        {
            if (!long.TryParse(id, out long requestId) || _store.Get(requestId) is not { } request)
            {
                await RespondAsync("This request no longer exists.", ephemeral: true);
                return;
            }

            bool accepted = action == "accept";
            string? note = string.IsNullOrWhiteSpace(modal.Note) ? null : modal.Note.Trim();

            if (!_store.TryDecide(requestId, accepted, Context.User.Id, note))
            {
                await RespondAsync("Someone has already answered this request.", ephemeral: true);
                return;
            }

            // Only the admin who answered sees this. After accepting, the link takes them to the OC page.
            await RespondAsync(accepted ? $"Sent. Set it up here: <{CrimesLink}>" : "Sent.", ephemeral: true);

            string verb = accepted ? "Accepted" : "Denied";

            // The admin message loses its buttons and shows the answer.
            await EditAsync(request.AdminChannelId, request.AdminMessageId,
                AdminText(request.RequesterId, request.Level, request.OriginChannelId,
                    $"**{verb}** by <@{Context.User.Id}>" + (note is null ? "" : $": {note}")),
                clearButtons: true);

            // The requester's channel: the pending text changes, and they are pinged with the answer.
            await EditAsync(request.OriginChannelId, request.OriginMessageId,
                OriginText(request.RequesterId, request.Level, $"**{verb}**"),
                clearButtons: false);

            if (await Context.Client.GetChannelAsync(request.OriginChannelId) is IMessageChannel origin)
            {
                // The admin is named in plain text, so they are not pinged.
                string admin = (Context.User as IGuildUser)?.DisplayName ?? Context.User.GlobalName ?? Context.User.Username;
                await origin.SendMessageAsync(
                    $"<@{request.RequesterId}>\nRequest {verb.ToLowerInvariant()} by {admin}" + (note is null ? "" : $"\n{note}"),
                    allowedMentions: new AllowedMentions { UserIds = { request.RequesterId } },
                    messageReference: request.OriginMessageId == 0 ? null : new MessageReference(request.OriginMessageId));
            }
        }

        private static string OriginText(ulong requester, int level, string status) =>
            $"<@{requester}> requested a level {level} OC\n{status}";

        private static string AdminText(ulong requester, int level, ulong originChannel, string? result) =>
            $"<@{requester}> requested a level {level} OC (<#{originChannel}>)" + (result is null ? "" : $"\n{result}");

        // Edits a message by id. Does nothing if it was deleted or can't be seen.
        private async Task EditAsync(ulong channelId, ulong messageId, string content, bool clearButtons)
        {
            if (messageId == 0) return;
            try
            {
                if (await Context.Client.GetChannelAsync(channelId) is IMessageChannel channel &&
                    await channel.GetMessageAsync(messageId) is IUserMessage message)
                {
                    await message.ModifyAsync(m =>
                    {
                        m.Content = content;
                        if (clearButtons) m.Components = new ComponentBuilder().Build();
                        m.AllowedMentions = AllowedMentions.None;
                    });
                }
            }
            catch (Exception)
            {
                // The message is gone: the answer was still saved and the requester is still pinged.
            }
        }
    }
}
