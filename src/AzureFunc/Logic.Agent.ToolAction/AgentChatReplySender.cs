using System;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Localization;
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
            var labels = new AgentTimesheetLabels(
                Total: localizer[TimesheetTotal], PeriodTotal: localizer[TimesheetPeriodTotal], HoursUnit: localizer[HoursUnit])
            {
                LocalizeType = type => LocalizeType(localizer, type)
            };

            var meetingLabels = new AgentMeetingLabels(
                Count: count => AgentMeetingHtml.SelectCountForm(
                    count, locale, localizer[MeetingCountOne], localizer[MeetingCountFew], localizer[MeetingCountMany]),
                Cancelled: localizer[MeetingCancelled])
            {
                MorePeople = localizer[MeetingMorePeople]
            };

            // A long report of time entries or a long list of meetings comes as several messages
            foreach (var meetingMessage in AgentMeetingHtml.Expand(AgentChoiceHtml.Expand(reply.Text), meetingLabels, locale))
            {
                foreach (var message in AgentTimesheetHtml.Expand(meetingMessage, labels, locale))
                {
                    await SendTextAsync(context, message, cancellationToken).ConfigureAwait(false);
                }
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

    // A type name of the service has a resource; a text written by the model has none and is shown as it is
    internal static string LocalizeType(IStringLocalizer localizer, string type)
    {
        if (AgentEntityCache.ValueTokenRegex().IsMatch(AgentEntityCache.CreateValueToken(type)) is false)
        {
            return type;
        }

        var localized = localizer[ValuePrefix + type];
        return localized.ResourceNotFound ? type : localized.Value;
    }

    private static async Task SendTextAsync(IChatContext context, string text, CancellationToken cancellationToken)
    {
        var answer = AgentRichHtml.Prepare(text);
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
