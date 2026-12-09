using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

using static AgentToolActionResource;

// Sends an answer of the in-bot agent: either the model text or the confirmation message of a prepared action
internal static class AgentChatReplySender
{
    internal const string CallbackPrefix = "agent-tool:";

    internal static string BuildCallbackData(string actionId, bool isConfirmed)
        =>
        string.Concat(CallbackPrefix, isConfirmed ? "c:" : "x:", actionId);

    internal static async Task SendAsync(IChatContext context, AgentChatReply reply, string locale, CancellationToken cancellationToken)
    {
        var localizer = context.GetLocalizer(BaseName);

        if (reply.Action is null)
        {
            foreach (var message in FormatText(reply.Text, locale, key => localizer[key] is { ResourceNotFound: false } value ? value.Value : null))
            {
                await SendTextAsync(context, message, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        var (richHtml, fallbackHtml) = AgentToolActionPreview.Build(reply.Action, localizer, locale);

        await context.Api.SendRichHtmlOrFallbackAsync(
            richHtml,
            fallbackHtml,
            // The buttons send their text as a regular message, so the decision stays in the chat.
            // The answer to this message removes the keyboard
            new BotReplyKeyboardMarkup
            {
                Keyboard = [[new(localizer[ConfirmButton]), new(localizer[CancelButton])]],
                ResizeKeyboard = true,
                OneTimeKeyboard = true
            },
            context.GetLogger<AgentChatReply>(),
            cancellationToken).ConfigureAwait(false);
    }

    internal static IEnumerable<AgentRichHtml.Result> FormatText(string text, string locale, Func<string, string?> translate)
    {
        string Translate(string key) => translate(key) ?? key;

        var labels = new AgentTimesheetLabels(
            Total: Translate(TimesheetTotal), PeriodTotal: Translate(TimesheetPeriodTotal), HoursUnit: Translate(HoursUnit))
        {
            LocalizeType = type => AgentEntityCache.ValueTokenRegex().IsMatch(AgentEntityCache.CreateValueToken(type))
                ? translate(ValuePrefix + type) ?? type
                : type
        };

        var meetingLabels = new AgentMeetingLabels(
            Count: count => AgentMeetingHtml.SelectCountForm(
                count, locale, Translate(MeetingCountOne), Translate(MeetingCountFew), Translate(MeetingCountMany)),
            Cancelled: Translate(MeetingCancelled))
        {
            MorePeople = Translate(MeetingMorePeople)
        };

        foreach (var meetingMessage in AgentMeetingHtml.Expand(AgentChoiceHtml.Expand(text), meetingLabels, locale))
        {
            foreach (var message in AgentTimesheetHtml.Expand(meetingMessage, labels, locale))
            {
                yield return AgentRichHtml.Prepare(message);
            }
        }
    }

    private static async Task SendTextAsync(IChatContext context, AgentRichHtml.Result answer, CancellationToken cancellationToken)
    {
        if (answer.IsRich)
        {
            await context.Api.SendRichHtmlOrFallbackAsync(
                answer.Html,
                AgentRichHtml.ToFallback(answer.Html),
                new BotReplyKeyboardRemove(),
                context.GetLogger<AgentChatReply>(),
                cancellationToken).ConfigureAwait(false);

            return;
        }

        _ = await context.Api.SendMessageAsync(
            new(answer.Html)
            {
                ParseMode = BotParseMode.Html,
                // Telegram requests the page of a link to build its preview. A text from a meeting may talk the model
                // into writing an address with the user data in it, so the data would leave without a click
                DisableWebPagePreview = true,
                ReplyMarkup = new BotReplyKeyboardRemove()
            },
            cancellationToken).ConfigureAwait(false);
    }
}
