using System;
using System.Globalization;
using System.Net;
using System.Resources;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal enum AgentScheduledTaskRunStatus
{
    Sent,
    NothingToSend,
    SignInRequired,
    Failed
}

internal interface IAgentScheduledTaskRunner
{
    ValueTask<AgentScheduledTaskRunStatus> RunAsync(AgentScheduledTask task, CancellationToken cancellationToken);
}

internal sealed class AgentScheduledTaskRunner(
    IAgentChatService chatService,
    IAgentScheduledTaskSender sender,
    IAgentScheduledTaskStore taskStore,
    IAgentHistoryStore historyStore,
    AgentMessageOption messageOption,
    ILogger logger) : IAgentScheduledTaskRunner
{
    private const string NothingToSend = "NOTHING_TO_SEND";

    private const string RequestFrame =
        "This is a scheduled run and the user is not in the chat. Do what the task says now. " +
        "Do not ask questions or change any data. If a condition of the task is not met, or there is nothing to tell the user, " +
        "answer with exactly NOTHING_TO_SEND and nothing else.\n\n";

    private static readonly ResourceManager Resources = new(
        "GarageGroup.Internal.Timesheet.Resources.AgentToolAction", typeof(AgentScheduledTaskRunner).Assembly);

    public async ValueTask<AgentScheduledTaskRunStatus> RunAsync(AgentScheduledTask task, CancellationToken cancellationToken)
    {
        var user = new AgentUserContext(task.TelegramUserId, task.TelegramChatId);
        var culture = CultureInfo.GetCultureInfo(AgentSignInPage.GetLocale(task.Locale));

        var header = BuildHeader(task.Text);

        try
        {
            AgentChatReply reply;
            try
            {
                reply = await chatService.SendAsync(
                    new(user, RequestFrame + task.Text, task.Locale) { IsScheduledRun = true }, cancellationToken).ConfigureAwait(false);
            }
            catch (AgentUserNotSignedInException)
            {
                _ = await taskStore.SetPausedAsync(
                    task.TelegramUserId, task.Id, true, null, cancellationToken).ConfigureAwait(false);
                await SendNoticeAsync(task, header, culture, "ScheduledRunSignInRequired", cancellationToken).ConfigureAwait(false);
                return AgentScheduledTaskRunStatus.SignInRequired;
            }

            if (reply.Action is not null)
            {
                // Drop the prepared action because scheduled runs never save it.
                await SendNoticeAsync(task, header, culture, "ScheduledRunChangeRequested", cancellationToken).ConfigureAwait(false);
                return AgentScheduledTaskRunStatus.Sent;
            }

            if (string.Equals(reply.Text.Trim(), NothingToSend, StringComparison.Ordinal))
            {
                return AgentScheduledTaskRunStatus.NothingToSend;
            }

            string? heading = header;
            foreach (var formatted in AgentChatReplySender.FormatText(reply.Text, task.Locale, key => Resources.GetString(key, culture)))
            {
                var message = heading is null ? formatted : formatted with
                {
                    Html = formatted.IsRich ? $"<p>{heading}</p>{formatted.Html}" : heading + "\n" + formatted.Html
                };

                await sender.SendAsync(task.TelegramChatId, message, cancellationToken).ConfigureAwait(false);
                heading = null;
            }

            await historyStore.AppendAsync(
                user,
                $"[System event, not a user message] The scheduled task with the following text has run and its answer was sent to the user:\n{task.Text}",
                reply.Text, messageOption.MaxHistoryMessageCount, cancellationToken).ConfigureAwait(false);

            return AgentScheduledTaskRunStatus.Sent;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Scheduled task run failed");

            try
            {
                await SendNoticeAsync(task, header, culture, "ScheduledRunFailed", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                logger.LogWarning(failure, "Failed to send the scheduled task failure notice");
            }

            return AgentScheduledTaskRunStatus.Failed;
        }
    }

    private static string BuildHeader(string taskText)
    {
        var taskLine = string.Join(' ', taskText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var text = new StringInfo(taskLine);
        if (text.LengthInTextElements > 60)
        {
            taskLine = text.SubstringByTextElements(0, 59) + "…";
        }

        return "⏰ " + WebUtility.HtmlEncode(taskLine);
    }

    private ValueTask SendNoticeAsync(
        AgentScheduledTask task, string header, CultureInfo culture, string key, CancellationToken cancellationToken)
        =>
        sender.SendAsync(
            task.TelegramChatId,
            new(header + "\n" + WebUtility.HtmlEncode(Resources.GetString(key, culture)!), IsRich: false),
            cancellationToken);
}
