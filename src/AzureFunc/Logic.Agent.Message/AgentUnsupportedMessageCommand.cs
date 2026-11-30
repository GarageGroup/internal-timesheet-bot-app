using System;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;

namespace GarageGroup.Internal.Timesheet;

using static AgentMessageResource;

// The last command of the bot: answers a message that no other command handles with a hint, so the user does not get
// the welcome again. An edited message is not passed to the agent: its answer to the original message has already been sent
internal sealed class AgentUnsupportedMessageCommand
    : IChatCommand<AgentUnsupportedMessageCommandIn, Unit>, IChatCommandParser<AgentUnsupportedMessageCommandIn>
{
    public Optional<AgentUnsupportedMessageCommandIn> Parse(ChatUpdate update)
        =>
        new AgentUnsupportedMessageCommandIn(
            update.EditedMessage is not null
                ? AgentUnsupportedMessageKind.Edited
                : update.Message is not null ? AgentUnsupportedMessageKind.Unsupported : AgentUnsupportedMessageKind.None);

    public async ValueTask<ChatCommandResult<Unit>> SendAsync(
        ChatCommandRequest<AgentUnsupportedMessageCommandIn, Unit> request, CancellationToken cancellationToken)
    {
        var context = request.Context;

        // Other updates, for example a changed membership of the chat, need no answer
        if (request.Value.Kind is not AgentUnsupportedMessageKind.None)
        {
            var localizer = context.GetLocalizer(BaseName);
            var hint = request.Value.Kind is AgentUnsupportedMessageKind.Edited ? EditedMessageHint : UnsupportedMessageHint;

            _ = await context.Api.SendMessageAsync(
                new(localizer[hint])
                {
                    ParseMode = BotParseMode.Html
                },
                cancellationToken).ConfigureAwait(false);
        }

        return context.CreateCompleteResult<Unit>(default);
    }
}

internal enum AgentUnsupportedMessageKind
{
    None,

    Edited,

    Unsupported
}

internal sealed record class AgentUnsupportedMessageCommandIn(AgentUnsupportedMessageKind Kind) : IChatCommandIn<Unit>
{
    public static string Type { get; } = "AgentUnsupportedMessage";
}
