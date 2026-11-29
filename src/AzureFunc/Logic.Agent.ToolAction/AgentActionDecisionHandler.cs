using System;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

using static AgentToolActionResource;

// Executes or cancels a prepared action and tells the user the result.
// The decision comes either from an inline button of an old card or as a text: the button of the reply keyboard
// sends its text as a regular message, and the user may type the same word
internal static class AgentActionDecisionHandler
{
    // inlineKeyboardMessageId is the message with the inline buttons to remove; null when the decision is a text
    internal static async ValueTask<ChatCommandResult<Unit>> HandleAsync(
        IChatContext context,
        AgentChatFeature chatFeature,
        AgentUserContext user,
        string actionId,
        bool isConfirmed,
        string telegramLanguageCode,
        int? inlineKeyboardMessageId,
        CancellationToken cancellationToken)
    {
        var localizer = context.GetLocalizer(BaseName);
        var locale = context.GetAgentLocale(telegramLanguageCode);

        AgentActionOutcome outcome;
        try
        {
            outcome = isConfirmed
                ? await context.WithTypingAsync(
                    token => chatFeature.Service.ConfirmActionAsync(user, actionId, locale, token).AsTask(),
                    cancellationToken).ConfigureAwait(false)
                : await chatFeature.Service.CancelActionAsync(user, actionId, cancellationToken).ConfigureAwait(false);
        }
        catch (AgentUserNotSignedInException)
        {
            // The action is kept, so the buttons stay: the user can confirm it after signing in again
            _ = await context.Api.SendHtmlModeTextAsync(localizer[SignInRequired], cancellationToken).ConfigureAwait(false);
            return context.CreateCompleteResult<Unit>(default);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            context.GetLogger<AgentChatReply>().LogError(exception, "Failed to process the agent action decision");
            _ = await context.Api.SendHtmlModeTextAndRemoveReplyKeyboardAsync(localizer[UnexpectedError], cancellationToken).ConfigureAwait(false);
            return context.CreateCancelledResult<Unit>();
        }

        if (inlineKeyboardMessageId is not null)
        {
            await TryRemoveInlineKeyboardAsync(context, inlineKeyboardMessageId.Value, cancellationToken).ConfigureAwait(false);
        }

        if (outcome.UserSettingsChanged)
        {
            CultureMiddleware.Invalidate(user.TelegramChatId);
        }

        if (outcome.Reply is not null)
        {
            // The answer removes the reply keyboard of the card or shows the keyboard of the next card
            await AgentChatReplySender.SendAsync(context, outcome.Reply, locale, cancellationToken).ConfigureAwait(false);
            return context.CreateCompleteResult<Unit>(default);
        }

        var text = outcome.Status switch
        {
            AgentActionStatus.Cancelled => localizer[Cancelled],
            AgentActionStatus.Succeeded => localizer[Succeeded],
            AgentActionStatus.PartiallySucceeded => localizer[PartiallySucceeded],
            AgentActionStatus.Failed => localizer[Failed],
            _ => localizer[NotFound]
        };

        _ = await context.Api.SendHtmlModeTextAndRemoveReplyKeyboardAsync(text, cancellationToken).ConfigureAwait(false);
        return context.CreateCompleteResult<Unit>(default);
    }

    private static async ValueTask TryRemoveInlineKeyboardAsync(IChatContext context, int messageId, CancellationToken cancellationToken)
    {
        try
        {
            _ = await context.Api.EditMessageReplyMarkupAsync(
                new(messageId) { ReplyMarkup = new() { InlineKeyboard = [] } },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            context.GetLogger<AgentChatReply>().LogWarning(exception, "Failed to remove the agent action keyboard");
        }
    }
}
