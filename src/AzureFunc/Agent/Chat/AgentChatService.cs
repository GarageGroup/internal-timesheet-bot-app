using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace GarageGroup.Internal.Timesheet;

// NoConfirmationFunctions contains '<tool>.<function>' keys of the tool calls the model may execute right away.
// Every other call is executed only after the user's confirmation
internal sealed record class AgentChatServiceOption(
    AgentMessageOption Message, IReadOnlySet<string> NoConfirmationFunctions, TimeSpan ActionTtl)
{
    // '<tool>.<function>' keys of the tool calls that change the user settings kept by the bot
    public IReadOnlySet<string> UserSettingsFunctions { get; init; } = new HashSet<string>();
}

internal sealed partial class AgentChatService(
    IAgentKernelFactory kernelFactory,
    IAgentToolLoader toolLoader,
    IAgentHistoryStore historyStore,
    IAgentActionStore actionStore,
    AgentEntityCache entityCache,
    AgentPromptProvider promptProvider,
    AgentChatServiceOption option,
    TimeProvider timeProvider,
    ILogger logger,
    IAgentUserRuleStore? userRuleStore = null,
    IAgentScheduledRequestStore? scheduledRequestStore = null)
    : IAgentChatService
{
    private const int MaxToolResultLength = 4000;

    // Outlook allows four simultaneous requests to a mailbox
    internal const int MaxParallelCalls = 4;

    public async ValueTask<AgentChatReply> SendAsync(AgentChatRequest request, CancellationToken cancellationToken)
    {
        var text = request.Text.Trim();
        if (request.IsScheduledRun is false && text.Length > option.Message.MaxTextLength)
        {
            throw new AgentChatException(
                AgentChatFailureCode.MessageTooLong, $"Message text must not exceed {option.Message.MaxTextLength} characters.");
        }

        var schedule = request.IsScheduledRun
            ? null
            : await CreateSchedulePluginAsync(request.User, request.Locale, cancellationToken).ConfigureAwait(false);
        await using var toolSet = await LoadToolsAsync(request.User, schedule, cancellationToken, request.IsScheduledRun).ConfigureAwait(false);

        if (request.IsScheduledRun is false)
        {
            // The buttons of a confirmation card are removed by the answer to any message. So an action that the user
            // has not confirmed before sending another message is cancelled: it must not be executed later out of sight
            foreach (var actionId in await actionStore.FindIdsAsync(request.User.TelegramUserId, cancellationToken).ConfigureAwait(false))
            {
                _ = await CancelActionAsync(
                    request.User, actionId, "The user has sent another message instead of confirming the prepared actions", cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        if (request.Image is not null)
        {
            // The history keeps text only, so the next turns know about the image from this note and from the answer
            text = text.Length is 0 ? ImageWithoutCommentText : ImageNotePrefix + text;
        }

        return await RunTurnAsync(request.User, toolSet, text, request.Locale, schedule, cancellationToken, request.Image, request.IsScheduledRun).ConfigureAwait(false);
    }

    public async ValueTask<string?> FindPendingActionIdAsync(AgentUserContext user, CancellationToken cancellationToken)
    {
        var actionIds = await actionStore.FindIdsAsync(user.TelegramUserId, cancellationToken).ConfigureAwait(false);
        return actionIds.Count > 0 ? actionIds[0] : null;
    }

    public async ValueTask<AgentActionOutcome> ConfirmActionAsync(
        AgentUserContext user, string actionId, string locale, CancellationToken cancellationToken)
    {
        // The tools are loaded first: if the user has to sign in again, the action stays available
        var schedule = await CreateSchedulePluginAsync(user, locale, cancellationToken).ConfigureAwait(false);
        await using var toolSet = await LoadToolsAsync(user, schedule, cancellationToken).ConfigureAwait(false);

        var action = await actionStore.TakeAsync(user.TelegramUserId, actionId, cancellationToken).ConfigureAwait(false);
        if (action is null || action.Calls.Length is 0 || action.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return new(AgentActionStatus.NotFound);
        }

        // The calls do not depend on each other, so they run in parallel and a failed one does not stop the rest.
        // Only a few run at once: a service may refuse the calls over its limit of simultaneous requests of one user,
        // as Outlook does for a mailbox
        using var throttle = new SemaphoreSlim(MaxParallelCalls);
        var results = await Task.WhenAll(
            action.Calls.Select(call => InvokeThrottledCallAsync(throttle, toolSet, user, call, schedule, cancellationToken)))
            .ConfigureAwait(false);

        var succeededCount = results.Count(static result => result.IsSucceeded);
        var status = succeededCount switch
        {
            0 => AgentActionStatus.Failed,
            _ when succeededCount == results.Length => AgentActionStatus.Succeeded,
            _ => AgentActionStatus.PartiallySucceeded
        };

        var eventText = BuildConfirmedEventText(action.Calls, results);

        var userSettingsChanged = action.Calls
            .Where((_, index) => results[index].IsSucceeded)
            .Any(call => option.UserSettingsFunctions.Contains(AgentToolInvocationFilter.GetKey(call.ToolName, call.FunctionName)));

        try
        {
            var reply = await RunTurnAsync(user, toolSet, eventText, locale, schedule, cancellationToken, afterConfirmation: true).ConfigureAwait(false);
            return new(status, action, reply)
            {
                UserSettingsChanged = userSettingsChanged || reply.UserSettingsChanged
            };
        }
        catch (AgentChatException exception)
        {
            // The action has already been processed, so the user gets a predefined message instead of the model answer
            logger.LogWarning(exception, "Failed to get the model answer about the executed agent action");
            return new(status, action)
            {
                UserSettingsChanged = userSettingsChanged
            };
        }
    }

    public ValueTask<AgentActionOutcome> CancelActionAsync(AgentUserContext user, string actionId, CancellationToken cancellationToken)
        =>
        CancelActionAsync(user, actionId, "The user has cancelled the prepared actions", cancellationToken);

    private async ValueTask<AgentActionOutcome> CancelActionAsync(
        AgentUserContext user, string actionId, string reason, CancellationToken cancellationToken)
    {
        var action = await actionStore.TakeAsync(user.TelegramUserId, actionId, cancellationToken).ConfigureAwait(false);
        if (action is null)
        {
            return new(AgentActionStatus.NotFound);
        }

        await historyStore.AppendAsync(
            user,
            $"[System event, not a user message] {reason}: " + DescribeCalls(action.Calls),
            "The actions have been cancelled and have not been executed.",
            option.Message.MaxHistoryMessageCount,
            cancellationToken).ConfigureAwait(false);

        return new(AgentActionStatus.Cancelled, action);
    }

    private async ValueTask<AgentScheduledRequestPlugin?> CreateSchedulePluginAsync(
        AgentUserContext user, string locale, CancellationToken cancellationToken)
    {
        if (scheduledRequestStore is null)
        {
            return null;
        }

        var zoneId = await entityCache.FindUserTimeZoneAsync(user.TelegramUserId, cancellationToken).ConfigureAwait(false);
        var zone = zoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var found)
            ? found
            : option.Message.TimeZone;

        return new(scheduledRequestStore, user.TelegramUserId, user.TelegramChatId, locale, zone, timeProvider,
            maxLength: option.Message.MaxScheduledRequestLength, maxCount: option.Message.MaxScheduledRequestCount);
    }

    private async ValueTask<AgentToolSet> LoadToolsAsync(
        AgentUserContext user, AgentScheduledRequestPlugin? schedule, CancellationToken cancellationToken, bool isScheduledRun = false)
    {
        var toolSet = await toolLoader.LoadAsync(user, cancellationToken).ConfigureAwait(false);

        if (isScheduledRun is false && userRuleStore is not null)
        {
            toolSet = toolSet.With(AgentUserRulePlugin.Create(
                userRuleStore, user.TelegramUserId, timeProvider, option.Message.MaxRuleLength, option.Message.MaxRuleCount));
        }

        return schedule is null ? toolSet : toolSet.With(schedule.CreatePlugin());
    }

    // The rules go after the system prompt and only into the prompt of their owner
    private async ValueTask<string> BuildPromptAsync(AgentUserContext user, string locale, CancellationToken cancellationToken, bool isScheduledRun)
    {
        var template = await promptProvider.BuildAsync(locale, cancellationToken).ConfigureAwait(false);
        var prompt = AgentSchedulePrompt.Apply(template, isScheduledRun is false && scheduledRequestStore is not null, logger);
        prompt = AgentPromptProvider.ApplyLimits(prompt, option.Message);

        if (userRuleStore is null)
        {
            return prompt;
        }

        var rules = await userRuleStore.GetAsync(user.TelegramUserId, cancellationToken).ConfigureAwait(false);

        foreach (var rule in rules)
        {
            // The confirmation of a deletion shows the text of the rule from the storage, not its identifier
            entityCache.Remember(user.TelegramUserId, rule.Id, new(rule.Text));
        }

        if (rules.Count > 0)
        {
            logger.LogInformation("The agent prompt of the user {userId} has {count} user rules", user.TelegramUserId, rules.Count);
        }

        return prompt + AgentUserRulePrompt.Build(rules);
    }

    internal const string ImageNotePrefix = "[The user has sent an image with this comment] ";

    internal const string ImageWithoutCommentText = "[The user has sent an image without a comment]";

    private async ValueTask<AgentChatReply> RunTurnAsync(
        AgentUserContext user,
        AgentToolSet toolSet,
        string text,
        string locale,
        AgentScheduledRequestPlugin? schedule,
        CancellationToken cancellationToken,
        AgentChatImage? image = null,
        bool isScheduledRun = false,
        bool afterConfirmation = false)
    {
        var kernel = kernelFactory.Create();
        if (isScheduledRun)
        {
            foreach (var plugin in toolSet.Plugins)
            {
                var functions = plugin.Where(function => option.UserSettingsFunctions.Contains(
                    AgentToolInvocationFilter.GetKey(plugin.Name, function.Name)) is false).ToArray();

                if (functions.Length > 0)
                {
                    kernel.Plugins.Add(KernelPluginFactory.CreateFromFunctions(plugin.Name, plugin.Description, functions));
                }
            }
        }
        else
        {
            kernel.Plugins.AddRange(toolSet.Plugins);
        }

        var filter = new AgentToolInvocationFilter(
            option.NoConfirmationFunctions, option.UserSettingsFunctions, entityCache, user.TelegramUserId, logger, schedule);
        kernel.AutoFunctionInvocationFilters.Add(filter);

        var history = new ChatHistory(await BuildPromptAsync(user, locale, cancellationToken, isScheduledRun).ConfigureAwait(false));
        var storedMessages = isScheduledRun ? [] : await historyStore.GetAsync(
            user, option.Message.MaxHistoryMessageCount, cancellationToken).ConfigureAwait(false);

        foreach (var message in storedMessages)
        {
            if (message.IsUser)
            {
                history.AddUserMessage(message.Text);
            }
            else
            {
                history.AddAssistantMessage(message.Text);
            }
        }

        if (image is null)
        {
            history.AddUserMessage(text);
        }
        else
        {
            history.AddUserMessage([new TextContent(text), new ImageContent(image.Data, image.MimeType)]);
        }

        var reply = await GetReplyAsync(kernel, history, cancellationToken, isScheduledRun).ConfigureAwait(false);
        var progressRetries = 0;
        var retriedTextCall = false;

        while (filter.CapturedCalls.Count is 0 && string.IsNullOrEmpty(reply) is false)
        {
            string instruction;
            if (DescribesCalls(reply, kernel.Plugins))
            {
                if (retriedTextCall || filter.CanContinue is false)
                {
                    throw new AgentChatException(
                        AgentChatFailureCode.Unknown, "The chat model has described the actions as text instead of calling the functions.");
                }

                retriedTextCall = true;
                instruction = CallsAsTextEvent;
            }
            else if (IsProgressReply(reply))
            {
                if (afterConfirmation || progressRetries >= 2 || filter.CanContinue is false)
                {
                    logger.LogWarning("Agent stopped after {Retries} progress retries, after confirmation: {Confirmed}", progressRetries, afterConfirmation);
                    throw new AgentChatException(AgentChatFailureCode.IncompleteResponse, "The model returned only a progress message.");
                }

                progressRetries++;
                instruction = ProgressEvent;
            }
            else
            {
                break;
            }

            logger.LogWarning("Continuing agent turn: {Reason}, progress retries: {Retries}",
                instruction == ProgressEvent ? "progress" : "call as text", progressRetries);
            history.AddAssistantMessage(reply);
            history.AddUserMessage(instruction);

            reply = await GetReplyAsync(kernel, history, cancellationToken, isScheduledRun).ConfigureAwait(false);
        }

        if (filter.CapturedCalls.Count > 0)
        {
            var action = new AgentPendingAction(
                Id: Guid.NewGuid().ToString("N"),
                User: user,
                Calls: [.. filter.CapturedCalls],
                ExpiresAt: timeProvider.GetUtcNow().Add(option.ActionTtl));

            // A scheduled action must never become available for confirmation from the chat.
            if (isScheduledRun)
            {
                return new(string.Empty, action);
            }

            await actionStore.SaveAsync(action, cancellationToken).ConfigureAwait(false);

            await historyStore.AppendAsync(
                user,
                text,
                // A record of the function calls, not a sample answer: the model must call the functions again, not write this
                "[Record of my function calls, not shown to the user] " + DescribeCalls(action.Calls) + " " +
                "The bot has shown them to the user with one confirmation button. They have not been executed yet.",
                option.Message.MaxHistoryMessageCount,
                cancellationToken).ConfigureAwait(false);

            return new(string.Empty, action)
            {
                UserSettingsChanged = filter.UserSettingsChanged
            };
        }

        if (string.IsNullOrEmpty(reply))
        {
            throw new AgentChatException(AgentChatFailureCode.EmptyResponse, "The chat model has returned an empty response.");
        }

        // The history keeps the restored answer too, so the next turns do not rely on a lossy copy
        reply = AgentTimesheetHtml.Restore(reply, filter.Timesheets);

        if (isScheduledRun is false)
        {
            await historyStore.AppendAsync(
                user, text, reply, option.Message.MaxHistoryMessageCount, cancellationToken).ConfigureAwait(false);
        }

        return new(reply)
        {
            UserSettingsChanged = filter.UserSettingsChanged
        };
    }

    internal const string ProgressEvent =
        "[System event, not a user message] A progress message ends this turn. Continue now using the tool results already " +
        "in this turn. Do not repeat completed actions. Call remaining tools or give the final answer. " +
        "If blocked, explain what is missing or ask for clarification.";

    // Match only standalone acknowledgements. A report, question or error following the phrase must survive.
    internal static bool IsProgressReply(string reply)
        =>
        reply.Length <= 160 && ProgressPattern().IsMatch(reply.Trim(' ', '.', '…', '!', '*', '⏳'));

    [GeneratedRegex(
        @"\A(?:(?:подождите(?: немного)?|пожалуйста, подождите|одну минуту|хорошо|please wait|one moment)[,. ]+)?" +
        @"(?:(?:сейчас |уже )?(?:выполняю|проверю|проверяю|начинаю обработку|обрабатываю|собираю|формирую|готовлю|составляю)" +
        @"(?: (?:запрос|задачу|отч[её]т|данные|списания|сотрудников|остальных сотрудников|данные сотрудников|результаты))?" +
        @"(?:[, .]+(?:это займ[её]т некоторое время|подождите немного))?" +
        @"|подождите(?: немного)?|одну минуту|please wait|one moment|(?:i['’]m )?(?:working on it|checking now|preparing the report))\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProgressPattern();

    internal const string CallsAsTextEvent =
        "[System event, not a user message] Your previous answer wrote the actions as text instead of calling the functions. " +
        "NOTHING has been prepared, and the user has no confirmation button. Never write function names or their arguments " +
        "as text. Call the functions now, all of them in one answer; if a parameter is missing, ask the user about it instead.";

    private async Task<string?> GetReplyAsync(
        Kernel kernel, ChatHistory history, CancellationToken cancellationToken, bool isScheduledRun)
    {
        try
        {
            var started = timeProvider.GetTimestamp();
            var result = await kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(
                history,
                new PromptExecutionSettings
                {
                    // Several actions requested by the user come as several tool calls of one model answer
                    FunctionChoiceBehavior = FunctionChoiceBehavior.Auto(options: new() { AllowParallelCalls = true })
                },
                kernel,
                cancellationToken).ConfigureAwait(false);

            var usage = result.Metadata?.GetValueOrDefault("Usage") as OpenAI.Chat.ChatTokenUsage;
            logger.LogInformation(
                "Agent completion in {ElapsedMs} ms, finish: {FinishReason}, final model response tokens: {InputTokens} in, {OutputTokens} out",
                timeProvider.GetElapsedTime(started).TotalMilliseconds, result.Metadata?.GetValueOrDefault("FinishReason"),
                usage?.InputTokenCount, usage?.OutputTokenCount);

            return result.Content?.Trim();
        }
        catch (Exception exception) when (
            exception is not OperationCanceledException && (isScheduledRun is false || exception is not AgentUserNotSignedInException))
        {
            throw new AgentChatException(AgentChatFailureCode.Unknown, "The chat model request has failed.", exception);
        }
    }

    // True if the text names a function that needs confirmation and contains JSON arguments,
    // like "'create-timesheet' with the arguments {"date":...}"
    private bool DescribesCalls(string? reply, IEnumerable<KernelPlugin> plugins)
    {
        if (string.IsNullOrEmpty(reply) || reply.Contains("{\"", StringComparison.Ordinal) is false)
        {
            return false;
        }

        return plugins
            .SelectMany(static plugin => plugin.Select(function => (plugin.Name, function.Name)))
            .Where(function => AgentToolInvocationFilter.RequiresConfirmation(
                option.NoConfirmationFunctions, function.Item1, function.Item2, scheduledRequestStore is not null))
            .Any(function => reply.Contains(function.Item2, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<CallResult> InvokeThrottledCallAsync(
        SemaphoreSlim throttle, AgentToolSet toolSet, AgentUserContext user, AgentActionCall call, AgentScheduledRequestPlugin? schedule,
        CancellationToken cancellationToken)
    {
        await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return await InvokeCallAsync(toolSet, user, call, schedule, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            throttle.Release();
        }
    }

    private async Task<CallResult> InvokeCallAsync(
        AgentToolSet toolSet, AgentUserContext user, AgentActionCall call, AgentScheduledRequestPlugin? schedule,
        CancellationToken cancellationToken)
    {
        var function = toolSet.Plugins
            .FirstOrDefault(plugin => string.Equals(plugin.Name, call.ToolName, StringComparison.Ordinal))?
            .FirstOrDefault(function => string.Equals(function.Name, call.FunctionName, StringComparison.Ordinal));

        if (function is null)
        {
            return new(IsSucceeded: false, "The operation is no longer available.");
        }

        try
        {
            if (schedule is not null && call.ToolName is AgentScheduledRequestPlugin.PluginName &&
                call.FunctionName is AgentScheduledRequestPlugin.CreateFunctionName &&
                call.Arguments.FirstOrDefault(static argument => argument.Name is AgentScheduledRequestPlugin.ZonePreviewName) is { } zone)
            {
                // The request is created with the time zone and the date of the card the user has confirmed
                var confirmed = schedule.WithTimeZone(TimeZoneInfo.FindSystemTimeZoneById(zone.Value));
                if (call.Arguments.FirstOrDefault(static argument => argument.Name is AgentScheduledRequestPlugin.DatePreviewName) is { } date)
                {
                    confirmed = confirmed.WithOnceDate(DateOnly.ParseExact(date.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture));
                }

                function = confirmed.CreatePlugin()[call.FunctionName];
            }

            var result = await function.InvokeAsync(new Kernel(), ReadArguments(call.ArgumentsJson), cancellationToken).ConfigureAwait(false);
            var resultText = result.ToString();

            // The model may refer to an object created by the action in the next request, for example to move a new meeting,
            // so the confirmation of that request needs its name as well
            await entityCache.RememberAsync(user.TelegramUserId, resultText, cancellationToken).ConfigureAwait(false);

            return new(IsSucceeded: true, resultText);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "The confirmed agent action {tool}.{function} has failed", call.ToolName, call.FunctionName);
            return new(IsSucceeded: false, DescribeFailure(exception));
        }
    }

    // The service explains a rejected request in the 'detail' of a problem response, for example a closed period.
    // The model gets this reason, so it can tell the user why the action has not been executed
    internal static string DescribeFailure(Exception exception)
    {
        if (exception is not HttpOperationException { ResponseContent: { Length: > 0 } content } httpException)
        {
            return "The request has failed: " + exception.Message;
        }

        var status = httpException.StatusCode is null ? string.Empty : $" with the status {(int)httpException.StatusCode}";
        return $"The service has rejected the request{status}. Reason: {ReadProblemDetail(content) ?? content.Trim()}";
    }

    private static string? ReadProblemDetail(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);

            if (document.RootElement.ValueKind is not JsonValueKind.Object ||
                document.RootElement.TryGetProperty("detail", out var detail) is false ||
                detail.ValueKind is not JsonValueKind.String)
            {
                return null;
            }

            return string.IsNullOrWhiteSpace(detail.GetString()) ? null : detail.GetString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string BuildConfirmedEventText(AgentActionCall[] calls, CallResult[] results)
    {
        // The results share the length limit, so a large batch does not overflow the model context
        var maxResultLength = Math.Max(200, MaxToolResultLength / calls.Length);
        var builder = new StringBuilder("[System event, not a user message] The user has confirmed the prepared actions.");

        for (var index = 0; index < calls.Length; index++)
        {
            _ = builder
                .Append("\n").Append(index + 1).Append(". '").Append(calls[index].FunctionName)
                .Append("' with the arguments ").Append(calls[index].ArgumentsJson)
                .Append(results[index].IsSucceeded ? " — EXECUTED. Result: " : " — NOT executed. Error: ")
                .Append(Truncate(results[index].Text, maxResultLength));
        }

        var failedCount = results.Count(static result => result.IsSucceeded is false);
        _ = builder.Append("\n").Append(
            failedCount switch
            {
                0 => "All the actions have been executed. Tell the user the outcome in one short sentence.",
                _ when failedCount == calls.Length => "None of the actions has been executed. Tell the user so in one short sentence.",
                _ => $"{calls.Length - failedCount} of {calls.Length} actions have been executed. Tell the user how many have been executed " +
                    "and list each action that has NOT been executed, so the user can repeat it."
            });

        return builder
            // The bot adds the totals of a day to the block itself. A request for totals here makes the model add a summary block
            .Append(" If the executed actions changed time entries, get the entries of the affected days and show them in a <timesheets> block.")
            .Append(" Do not add a <summary> block.")
            .ToString();
    }

    private static string DescribeCalls(AgentActionCall[] calls)
        =>
        string.Join("; ", calls.Select(static call => $"'{call.FunctionName}' with the arguments {call.ArgumentsJson}")) + ".";

    private sealed record class CallResult(bool IsSucceeded, string Text);

    private static KernelArguments ReadArguments(string argumentsJson)
    {
        var arguments = new KernelArguments();
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(argumentsJson) ?? [];

        foreach (var value in values)
        {
            arguments[value.Key] = value.Value.ValueKind switch
            {
                JsonValueKind.String => value.Value.GetString(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => value.Value
            };
        }

        return arguments;
    }

    private static string Truncate(string value, int maxLength)
        =>
        value.Length > maxLength ? value[..maxLength] : value;
}
