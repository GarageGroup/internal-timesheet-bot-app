using System;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

using static AgentToolActionResource;

// Handles the Confirm and Cancel buttons of an action prepared by the in-bot agent
internal sealed class AgentToolActionCommand(AgentChatFeature chatFeature)
    : IChatCommand<AgentToolActionCommandIn, Unit>, IChatCommandParser<AgentToolActionCommandIn>
{
    public Optional<AgentToolActionCommandIn> Parse(ChatUpdate update)
    {
        var callback = update.CallbackQuery;
        var message = callback?.Message;
        var data = callback?.Data;

        if (callback is null || message is null || data is null ||
            data.StartsWith(AgentChatReplySender.CallbackPrefix, StringComparison.Ordinal) is false)
        {
            return default;
        }

        var value = data.AsSpan(AgentChatReplySender.CallbackPrefix.Length);
        if (value.Length < 3 || value[1] is not ':' || value[0] is not ('c' or 'x'))
        {
            return default;
        }

        return new AgentToolActionCommandIn(
            TelegramUserId: callback.From.Id,
            TelegramChatId: message.Chat.Id,
            TelegramMessageId: message.MessageId,
            ActionId: value[2..].ToString(),
            IsConfirmed: value[0] is 'c',
            Locale: callback.From.LanguageCode.OrEmpty());
    }

    public ValueTask<ChatCommandResult<Unit>> SendAsync(
        ChatCommandRequest<AgentToolActionCommandIn, Unit> request, CancellationToken cancellationToken)
        =>
        AgentActionDecisionHandler.HandleAsync(
            context: request.Context,
            chatFeature: chatFeature,
            user: new(request.Value.TelegramUserId, request.Value.TelegramChatId),
            actionId: request.Value.ActionId,
            isConfirmed: request.Value.IsConfirmed,
            telegramLanguageCode: request.Value.Locale,
            inlineKeyboardMessageId: request.Value.TelegramMessageId,
            cancellationToken: cancellationToken);
}
