using System;
using System.Globalization;
using System.Net;
using System.Resources;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal enum AgentScheduledRequestRunStatus
{
    Sent,
    NothingToSend,
    SignInRequired,
    Failed
}

internal interface IAgentScheduledRequestRunner
{
    ValueTask<AgentScheduledRequestRunStatus> RunAsync(AgentScheduledRequest request, CancellationToken cancellationToken);
}

internal sealed class AgentScheduledRequestRunner(
    IAgentChatService chatService,
    IAgentScheduledRequestSender sender,
    IAgentScheduledRequestStore requestStore,
    IAgentHistoryStore historyStore,
    AgentMessageOption messageOption,
    ILogger logger) : IAgentScheduledRequestRunner
{
    private const string NothingToSend = "NOTHING_TO_SEND";

    private const string RequestFrame =
        "This is a scheduled run and the user is not in the chat. Do what the request says now. " +
        "Do not ask questions or change any data. If a condition of the request is not met, or there is nothing to tell the user, " +
        "answer with exactly NOTHING_TO_SEND and nothing else.\n\n";

    private static readonly ResourceManager Resources = new(
        "GarageGroup.Internal.Timesheet.Resources.AgentToolAction", typeof(AgentScheduledRequestRunner).Assembly);

    public async ValueTask<AgentScheduledRequestRunStatus> RunAsync(AgentScheduledRequest request, CancellationToken cancellationToken)
    {
        var user = new AgentUserContext(request.TelegramUserId, request.TelegramChatId);
        var culture = CultureInfo.GetCultureInfo(AgentSignInPage.GetLocale(request.Locale));

        var header = BuildHeader(request.Text);

        try
        {
            AgentChatReply reply;
            try
            {
                reply = await chatService.SendAsync(
                    new(user, RequestFrame + request.Text, request.Locale) { IsScheduledRun = true }, cancellationToken).ConfigureAwait(false);
            }
            catch (AgentUserNotSignedInException)
            {
                _ = await requestStore.SetPausedAsync(
                    request.TelegramUserId, request.Id, true, null, cancellationToken).ConfigureAwait(false);
                await SendNoticeAsync(request, header, culture, "ScheduledRunSignInRequired", cancellationToken).ConfigureAwait(false);
                return AgentScheduledRequestRunStatus.SignInRequired;
            }

            if (reply.Action is not null)
            {
                // Drop the prepared action because scheduled runs never save it.
                await SendNoticeAsync(request, header, culture, "ScheduledRunChangeRequested", cancellationToken).ConfigureAwait(false);
                return AgentScheduledRequestRunStatus.Sent;
            }

            if (string.Equals(reply.Text.Trim(), NothingToSend, StringComparison.Ordinal))
            {
                return AgentScheduledRequestRunStatus.NothingToSend;
            }

            string? heading = header;
            foreach (var formatted in AgentChatReplySender.FormatText(reply.Text, request.Locale, key => Resources.GetString(key, culture)))
            {
                var message = heading is null ? formatted : formatted with
                {
                    Html = formatted.IsRich ? $"<p>{heading}</p>{formatted.Html}" : heading + "\n" + formatted.Html
                };

                await sender.SendAsync(request.TelegramChatId, message, cancellationToken).ConfigureAwait(false);
                heading = null;
            }

            await historyStore.AppendAsync(
                user,
                $"[System event, not a user message] The scheduled request with the following text has run and its answer was sent to the user:\n{request.Text}",
                reply.Text, messageOption.MaxHistoryMessageCount, cancellationToken).ConfigureAwait(false);

            return AgentScheduledRequestRunStatus.Sent;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Scheduled request run failed");

            try
            {
                await SendNoticeAsync(request, header, culture, "ScheduledRunFailed", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                logger.LogWarning(failure, "Failed to send the scheduled request failure notice");
            }

            return AgentScheduledRequestRunStatus.Failed;
        }
    }

    private static string BuildHeader(string requestText)
    {
        var requestLine = string.Join(' ', requestText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var text = new StringInfo(requestLine);
        if (text.LengthInTextElements > 60)
        {
            requestLine = text.SubstringByTextElements(0, 59) + "…";
        }

        return "⏰ " + WebUtility.HtmlEncode(requestLine);
    }

    private ValueTask SendNoticeAsync(
        AgentScheduledRequest request, string header, CultureInfo culture, string key, CancellationToken cancellationToken)
        =>
        sender.SendAsync(
            request.TelegramChatId,
            new(header + "\n" + WebUtility.HtmlEncode(Resources.GetString(key, culture)!), IsRich: false),
            cancellationToken);
}
