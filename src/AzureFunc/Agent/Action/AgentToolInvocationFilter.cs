using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;

namespace GarageGroup.Internal.Timesheet;

// Runs around every tool call requested by the model. A call is executed right away only if its function is listed
// as not requiring confirmation. Any other call is captured instead. The model may request several calls in one answer:
// all of them are captured, and the model turn ends after the last one.
// Results of the executed calls are scanned for names of objects and for time entries
internal sealed class AgentToolInvocationFilter(
    IReadOnlySet<string> noConfirmationFunctions,
    IReadOnlySet<string> userSettingsFunctions,
    AgentEntityCache entityCache,
    long telegramUserId,
    ILogger logger,
    AgentScheduledRequestPlugin? schedule = null)
    : IAutoFunctionInvocationFilter
{
    internal const string PreparedResult =
        "The action has been prepared and is shown to the user for confirmation. It has NOT been executed yet.";

    // The preview and the stored action have size limits, so the number of calls prepared at once is limited too
    internal const int MaxCapturedCalls = 25;

    internal const string TooManyCallsResult =
        "Too many actions were requested at once. NONE of them has been prepared or executed. " +
        "Do not call these functions again in this turn. Tell the user to split the request into smaller parts.";

    // A list returned to the model is always limited: a function with the 'top' parameter gets the default value
    // if the model has not passed one, and a larger value is reduced to the maximum
    internal const string TopParameterName = "top";

    internal const int DefaultTop = 20;

    internal const int MaxTop = 50;

    // A search by name finds nothing if the user has written the name differently: in another alphabet, by ear,
    // with a typo. The model rarely asks for the projects of the user on its own then, so the bot adds them to the empty result
    internal const string SearchProjectsFunctionName = "search-projects";

    internal const string GetProjectsFunctionName = "get-projects";

    internal const string EmptySearchNote =
        "[Note of the bot, not a part of the service response] The search has found no projects with this text. " +
        "The user may have written the name differently from how it is stored: in another alphabet, by ear, with a typo " +
        "or in an inflected form. Below are the projects of the user, the recently used ones first. Compare their names " +
        "with what the user wrote by sound and by spelling. If one name fits, treat it as the project and ask the user " +
        "to confirm it; if several fit, offer them as a choice. Only if none fits, search again with another spelling " +
        "or tell the user that the project has not been found. Projects of the user: ";

    internal const string EmptySearchRepeatedNote =
        "[Note of the bot, not a part of the service response] The search has found no projects with this text either. " +
        "Use the projects of the user from the note to the previous search result.";

    private readonly List<AgentActionCall> capturedCalls = [];

    private bool isLimitExceeded;

    private bool areUserProjectsAdded;

    public IReadOnlyList<AgentActionCall> CapturedCalls
        =>
        capturedCalls;

    // Time entries returned by the tools in this turn: the answer shows them instead of their copy made by the model
    public AgentTimesheetSnapshot Timesheets { get; } = new();

    // True when a function that changes the user settings has been executed in this turn
    public bool UserSettingsChanged { get; private set; }

    public bool CanContinue { get; private set; } = true;

    internal const string AnyFunction = "*";

    internal static string GetKey(string? toolName, string functionName)
        =>
        $"{toolName}.{functionName}";

    // A function is executed without confirmation only if it is listed explicitly or the whole tool is listed with '*'
    internal static bool RequiresConfirmation(
        IReadOnlySet<string> noConfirmationFunctions, string? toolName, string functionName, bool scheduleConnected = false)
        =>
        toolName switch
        {
            AgentEmployeeSummaryPlugin.PluginName => functionName is not AgentEmployeeSummaryPlugin.FunctionName,
            AgentScheduledRequestPlugin.PluginName when scheduleConnected => functionName is not AgentScheduledRequestPlugin.ListFunctionName,
            _ => noConfirmationFunctions.Contains(GetKey(toolName, functionName)) is false &&
                noConfirmationFunctions.Contains(GetKey(toolName, AnyFunction)) is false
        };

    public async Task OnAutoFunctionInvocationAsync(
        AutoFunctionInvocationContext context, Func<AutoFunctionInvocationContext, Task> next)
    {
        var function = context.Function;
        var requiresConfirmation = RequiresConfirmation(noConfirmationFunctions, function.PluginName, function.Name, schedule is not null);
        var isRead = requiresConfirmation is false &&
            userSettingsFunctions.Contains(GetKey(function.PluginName, function.Name)) is false;
        CanContinue &= isRead;

        try
        {
            await InvokeAsync(context, next, requiresConfirmation).ConfigureAwait(false);
            logger.LogInformation("Agent tool {Tool}.{Function} handled, immediate read: {Read}", function.PluginName, function.Name, isRead);
        }
        catch (Exception)
        {
            logger.LogWarning("Agent tool {Tool}.{Function} failed", function.PluginName, function.Name);
            throw;
        }
    }

    private async Task InvokeAsync(
        AutoFunctionInvocationContext context, Func<AutoFunctionInvocationContext, Task> next, bool requiresConfirmation)
    {
        var function = context.Function;

        if (context.Arguments is KernelArguments modelArguments)
        {
            NormalizeArguments(function.Metadata.Parameters, modelArguments);
        }

        if (requiresConfirmation is false)
        {
            if (LimitTop(context) is KernelArguments limitedArguments)
            {
                // The context has no arguments to change, so the function is invoked here with the limit
                context.Result = await function.InvokeAsync(
                    context.Kernel, limitedArguments, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                try
                {
                    await next(context).ConfigureAwait(false);
                }
                catch (HttpOperationException exception) when (
                    exception.StatusCode is HttpStatusCode.NotFound &&
                    string.Equals(function.PluginName, AgentToolOption.ProductionCalendarName, StringComparison.OrdinalIgnoreCase) &&
                    function.Name is AgentToolOption.ProductionCalendarReadOperation)
                {
                    context.Result = new(function, "The production calendar has no data for this date (404).");
                }
            }

            var resultText = context.Result.ToString();
            // The personal snapshot is keyed by date only. A colleague's entries must never replace the user's.
            if (function.Name is "get-timesheets-by-users")
            {
                Timesheets.RememberEmployee(context.Arguments, resultText);
            }
            else if (function.Name is not ("search-users" or "get-pto-requests" or AgentEmployeeSummaryPlugin.FunctionName))
            {
                await entityCache.RememberAsync(telegramUserId, resultText, context.CancellationToken).ConfigureAwait(false);
                Timesheets.Remember(context.Arguments, resultText);
            }

            if (IsEmptyProjectSearch(function, resultText))
            {
                context.Result = new(function, await AddUserProjectsAsync(context, resultText).ConfigureAwait(false));
            }

            UserSettingsChanged |= userSettingsFunctions.Contains(GetKey(function.PluginName, function.Name));

            // The calls are processed one by one, so the turn ends only after the last call of the model answer
            context.Terminate = capturedCalls.Count > 0 && IsLastCall(context);
            return;
        }

        if (isLimitExceeded || capturedCalls.Count >= MaxCapturedCalls)
        {
            // The model gets the refusal for every call and explains it to the user in its answer
            isLimitExceeded = true;
            capturedCalls.Clear();

            context.Result = new(function, TooManyCallsResult);
            return;
        }

        var arguments = (context.Arguments ?? [])
            .Where(static argument => argument.Value is not null)
            .ToDictionary(static argument => argument.Key, static argument => ToJsonElement(argument.Value!), StringComparer.Ordinal);

        AgentActionArgument[] previewArguments;
        if (schedule is not null && function.PluginName is AgentScheduledRequestPlugin.PluginName)
        {
            try
            {
                var plugin = schedule;

                // Without a time zone from the user the request gets the time zone of the user's Outlook
                if (function.Name is AgentScheduledRequestPlugin.CreateFunctionName && arguments.ContainsKey("timeZone") is false &&
                    await AgentUserTimeZoneLoader.FindAsync(
                        context.Kernel, noConfirmationFunctions, entityCache, telegramUserId, schedule.Now, logger, context.CancellationToken)
                        .ConfigureAwait(false) is { } userTimeZone)
                {
                    plugin = schedule.WithTimeZone(userTimeZone);
                }

                previewArguments = await plugin.GetPreviewAsync(function.Name, arguments, context.CancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException exception)
            {
                context.Result = new(function, exception.Message);
                return;
            }
            catch (JsonException)
            {
                context.Result = new(function, "DaysOfWeek must be a list of English day names and DayOfMonth must be an integer.");
                return;
            }
        }
        else
        {
            var meetingJson = await LoadMeetingAsync(context, arguments).ConfigureAwait(false);
            var preview = new List<AgentActionArgument>(arguments.Count);
            foreach (var argument in arguments)
            {
                preview.Add(
                    await CreateArgumentAsync(argument.Key, argument.Value, context.CancellationToken).ConfigureAwait(false));
            }

            await AddAttendeeStatusesAsync(context, arguments, meetingJson, preview).ConfigureAwait(false);
            previewArguments = [.. preview];
        }

        capturedCalls.Add(
            new(
                ToolName: function.PluginName.OrEmpty(),
                FunctionName: function.Name,
                ArgumentsJson: JsonSerializer.Serialize(arguments),
                Arguments: previewArguments));

        context.Result = new(function, PreparedResult);

        // The preview is built by the bot from the captured arguments, so another model request is not needed
        context.Terminate = IsLastCall(context);
    }

    private static bool IsEmptyProjectSearch(KernelFunction function, string resultText)
    {
        if (string.Equals(function.Name, SearchProjectsFunctionName, StringComparison.OrdinalIgnoreCase) is false)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(resultText))
        {
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(resultText);
            var root = document.RootElement;

            if (root.ValueKind is JsonValueKind.Array)
            {
                return root.GetArrayLength() is 0;
            }

            // A failure of the service is described with a status, it is not an empty result
            if (root.ValueKind is not JsonValueKind.Object || root.TryGetProperty("status", out _))
            {
                return false;
            }

            // The service may leave out an empty list instead of writing it as an empty array
            return root.TryGetProperty("projects", out var projects) is false ||
                projects.ValueKind is JsonValueKind.Null ||
                projects.ValueKind is JsonValueKind.Array && projects.GetArrayLength() is 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Returns the empty search result with the projects of the user. They are requested once per turn;
    // the search result is returned as it is if they cannot be requested without confirmation or the request fails
    // A change of a meeting shows its old values struck out: the end, the time zone it was set in and the rule of a series.
    // The model may not have read the meeting in this conversation, or list_meetings gave it without these values,
    // so the bot reads the meeting itself before the change is shown
    internal const string GetMeetingFunctionName = "get_meeting";

    internal const string MeetingIdName = "meetingId";

    private static readonly string[] MeetingChangeFunctionNames = ["update_meeting", "cancel_meeting", "respond_meeting"];

    private static readonly string[] GetMeetingArgumentNames = [MeetingIdName, "meetingStart", "meetingSubject"];

    // The meetings read in this turn by their ids; null for a meeting that could not be read
    private readonly Dictionary<string, string?> loadedMeetings = new(StringComparer.Ordinal);

    // Returns the meeting as get_meeting gave it, or null if it is not read
    private async Task<string?> LoadMeetingAsync(AutoFunctionInvocationContext context, Dictionary<string, JsonElement> arguments)
    {
        var pluginName = context.Function.PluginName;

        if (MeetingChangeFunctionNames.Contains(context.Function.Name, StringComparer.OrdinalIgnoreCase) is false ||
            arguments.TryGetValue(MeetingIdName, out var meetingId) is false || meetingId.ValueKind is not JsonValueKind.String ||
            string.IsNullOrWhiteSpace(meetingId.GetString()))
        {
            return null;
        }

        if (loadedMeetings.TryGetValue(meetingId.GetString()!, out var loaded))
        {
            return loaded;
        }

        if (RequiresConfirmation(noConfirmationFunctions, pluginName, GetMeetingFunctionName) ||
            context.Kernel.Plugins.TryGetFunction(pluginName, GetMeetingFunctionName, out var getMeeting) is false)
        {
            return null;
        }

        loadedMeetings[meetingId.GetString()!] = null;

        try
        {
            // Only the arguments the function has are passed: an unknown argument may be rejected
            var getArguments = new KernelArguments();
            foreach (var name in GetMeetingArgumentNames)
            {
                if (arguments.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.String &&
                    getMeeting.Metadata.Parameters.Any(parameter => parameter.Name == name))
                {
                    getArguments[name] = value.GetString();
                }
            }

            var result = await getMeeting.InvokeAsync(context.Kernel, getArguments, context.CancellationToken).ConfigureAwait(false);
            var text = result.ToString();

            await entityCache.RememberAsync(telegramUserId, text, context.CancellationToken).ConfigureAwait(false);
            loadedMeetings[meetingId.GetString()!] = text;

            return text;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The change is shown with what the bot knows of the meeting
            logger.LogWarning(exception, "Failed to get the meeting before its change is shown");
            return null;
        }
    }

    // A new meeting and a change of the time or of the people of a meeting show whether every attendee is free at that time:
    // an icon after the name. The bot asks the calendar itself, so the statuses do not depend on the model.
    // Without get_schedule, or when it fails, the meeting is shown without the statuses
    private async Task AddAttendeeStatusesAsync(
        AutoFunctionInvocationContext context, Dictionary<string, JsonElement> arguments, string? meetingJson, List<AgentActionArgument> preview)
    {
        var pluginName = context.Function.PluginName;

        var request = context.Function.Name switch
        {
            AgentMeetingSchedule.CreateFunctionName => AgentMeetingSchedule.ForCreate(arguments),
            AgentMeetingSchedule.UpdateFunctionName => AgentMeetingSchedule.ForUpdate(arguments, meetingJson),
            _ => null
        };

        if (request is null ||
            RequiresConfirmation(noConfirmationFunctions, pluginName, AgentMeetingSchedule.FunctionName) ||
            context.Kernel.Plugins.TryGetFunction(pluginName, AgentMeetingSchedule.FunctionName, out var getSchedule) is false)
        {
            return;
        }

        AgentPersonStatus[] statuses;
        try
        {
            var scheduleArguments = new KernelArguments
            {
                ["people"] = JsonSerializer.SerializeToElement(request.People),
                ["from"] = request.From,
                ["to"] = request.To
            };

            // Only the arguments the function has are passed: an unknown argument may be rejected
            if (request.TimeZone is not null && getSchedule.Metadata.Parameters.Any(static parameter => parameter.Name is "timeZone"))
            {
                scheduleArguments["timeZone"] = request.TimeZone;
            }

            var result = await getSchedule.InvokeAsync(context.Kernel, scheduleArguments, context.CancellationToken).ConfigureAwait(false);
            statuses = AgentMeetingSchedule.ReadStatuses(result.ToString());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Failed to get the schedule of the attendees before the meeting is shown");
            return;
        }

        if (statuses.Length is 0)
        {
            return;
        }

        var listName = context.Function.Name is AgentMeetingSchedule.CreateFunctionName
            ? AgentMeetingSchedule.AttendeesName
            : AgentMeetingSchedule.AddAttendeesName;

        var index = preview.FindIndex(argument => argument.Name == listName);
        if (index >= 0 && arguments.TryGetValue(listName, out var list) && list.ValueKind is JsonValueKind.Array)
        {
            var items = list.EnumerateArray()
                .Where(static item => item.ValueKind is JsonValueKind.String)
                .Select(static item => item.GetString().OrEmpty())
                .ToArray();

            preview[index] = preview[index] with
            {
                Display = await DescribeAttendeesAsync(items, statuses, context.CancellationToken).ConfigureAwait(false)
            };
        }

        // The people who stay in a meeting moved to another time have no argument: they get a row of their own
        if (request.Existing.Length > 0)
        {
            preview.Add(
                new(
                    AgentMeetingSchedule.AttendeesName,
                    string.Join(", ", request.Existing),
                    await DescribeAttendeesAsync(request.Existing, statuses, context.CancellationToken).ConfigureAwait(false)));
        }
    }

    // "Anna Ivanova 🟢, Ivan Petrov 🔴": every attendee by the name, if it is known, with the icon of the status
    private async ValueTask<string> DescribeAttendeesAsync(string[] attendees, AgentPersonStatus[] statuses, CancellationToken cancellationToken)
    {
        var result = new string[attendees.Length];

        for (var index = 0; index < attendees.Length; index++)
        {
            var name = await entityCache.FindDisplayAsync(telegramUserId, attendees[index], cancellationToken).ConfigureAwait(false) ?? attendees[index];
            var icon = AgentScheduleIcon.Find(AgentMeetingSchedule.FindStatus(statuses, attendees[index]));

            result[index] = icon is null ? name : name + " " + icon;
        }

        return string.Join(", ", result);
    }

    private async Task<string> AddUserProjectsAsync(AutoFunctionInvocationContext context, string searchResultText)
    {
        if (areUserProjectsAdded)
        {
            return searchResultText + "\n" + EmptySearchRepeatedNote;
        }

        var pluginName = context.Function.PluginName;

        if (RequiresConfirmation(noConfirmationFunctions, pluginName, GetProjectsFunctionName) ||
            context.Kernel.Plugins.TryGetFunction(pluginName, GetProjectsFunctionName, out var getProjects) is false)
        {
            logger.LogWarning("The projects of the user cannot be requested for an empty project search");
            return searchResultText;
        }

        try
        {
            // The limit is passed only if the function has it: an unknown argument may be rejected
            var arguments = new KernelArguments();
            if (getProjects.Metadata.Parameters.Any(static parameter => parameter.Name is TopParameterName))
            {
                arguments[TopParameterName] = MaxTop;
            }

            var result = await getProjects.InvokeAsync(context.Kernel, arguments, context.CancellationToken).ConfigureAwait(false);

            var projectsText = result.ToString();
            if (string.IsNullOrWhiteSpace(projectsText))
            {
                return searchResultText;
            }

            await entityCache.RememberAsync(telegramUserId, projectsText, context.CancellationToken).ConfigureAwait(false);
            areUserProjectsAdded = true;

            return searchResultText + "\n" + EmptySearchNote + projectsText;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Failed to get the projects of the user for an empty project search");
            return searchResultText;
        }
    }

    // Returns the arguments to invoke the function with if the model has passed none, otherwise changes the passed ones
    private static KernelArguments? LimitTop(AutoFunctionInvocationContext context)
    {
        if (context.Function.Metadata.Parameters.Any(static parameter => parameter.Name is TopParameterName) is false)
        {
            return null;
        }

        if (context.Arguments is not KernelArguments arguments)
        {
            return new() { [TopParameterName] = DefaultTop };
        }

        var requested = arguments.TryGetValue(TopParameterName, out var value) &&
            int.TryParse(value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var top) && top > 0
            ? top
            : DefaultTop;

        arguments[TopParameterName] = Math.Min(requested, MaxTop);
        return null;
    }

    private static bool IsLastCall(AutoFunctionInvocationContext context)
        =>
        context.FunctionSequenceIndex >= context.FunctionCount - 1;

    // The connector passes every argument of the model as text: a list arrives as "[...]" and a flag as "True".
    // An OpenAPI function converts the text by its specification itself, an MCP function does not.
    // So a text value of a parameter that is not a string is turned into JSON of the type the parameter schema declares
    internal static void NormalizeArguments(IReadOnlyList<KernelParameterMetadata> parameters, KernelArguments arguments)
    {
        foreach (var parameter in parameters)
        {
            if (arguments.TryGetValue(parameter.Name, out var value) is false || value is not string text)
            {
                continue;
            }

            if (NormalizeValue(GetSchemaType(parameter), text) is JsonElement normalized)
            {
                arguments[parameter.Name] = normalized;
            }
        }
    }

    private static JsonElement? NormalizeValue(string? schemaType, string text)
    {
        switch (schemaType)
        {
            case "boolean" when bool.TryParse(text.Trim(), out var flag):
                return JsonSerializer.SerializeToElement(flag);

            case "array" or "object" or "integer" or "number":
                try
                {
                    using var document = JsonDocument.Parse(text);
                    return document.RootElement.Clone();
                }
                catch (JsonException)
                {
                    // The text is passed as is: the tool reports the wrong value to the model
                    return null;
                }

            default:
                return null;
        }
    }

    // The schema type is 'string' or ['string', 'null'] for an optional parameter
    private static string? GetSchemaType(KernelParameterMetadata parameter)
    {
        if (parameter.Schema?.RootElement is not { ValueKind: JsonValueKind.Object } schema ||
            schema.TryGetProperty("type", out var type) is false)
        {
            return null;
        }

        return type.ValueKind switch
        {
            JsonValueKind.String => type.GetString(),
            JsonValueKind.Array => type.EnumerateArray()
                .Where(static item => item.ValueKind is JsonValueKind.String)
                .Select(static item => item.GetString())
                .FirstOrDefault(static item => item is not "null"),
            _ => null
        };
    }

    internal static string FormatArgumentValue(JsonElement value)
        =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString().OrEmpty(),
            JsonValueKind.Number => value.GetDecimal().ToString("0.##", CultureInfo.InvariantCulture),
            // A list of strings, such as the email addresses of meeting attendees, is shown as text, not as JSON
            JsonValueKind.Array when value.EnumerateArray().All(static item => item.ValueKind is JsonValueKind.String)
                => string.Join(", ", value.EnumerateArray().Select(static item => item.GetString())),
            _ => value.GetRawText()
        };

    private async ValueTask<AgentActionArgument> CreateArgumentAsync(string name, JsonElement value, CancellationToken cancellationToken)
    {
        var text = FormatArgumentValue(value);

        var entity = value.ValueKind is JsonValueKind.String
            ? await entityCache.FindAsync(telegramUserId, text, cancellationToken).ConfigureAwait(false)
            : null;

        // In a list, such as the addresses of attendees, every known item is shown by its name
        var display = entity?.Display;
        if (value.ValueKind is JsonValueKind.Array && value.EnumerateArray().All(static item => item.ValueKind is JsonValueKind.String))
        {
            var items = value.EnumerateArray().Select(static item => item.GetString().OrEmpty()).ToArray();
            var names = new string[items.Length];

            for (var index = 0; index < items.Length; index++)
            {
                names[index] = await entityCache.FindDisplayAsync(telegramUserId, items[index], cancellationToken).ConfigureAwait(false)
                    ?? items[index];
            }

            display = names.SequenceEqual(items) ? null : string.Join(", ", names);
        }

        // The named time zone of a meeting carries the time zone of the user: the preview shows the time of the user
        if (name is "timeZone" &&
            await entityCache.FindUserTimeZoneAsync(telegramUserId, cancellationToken).ConfigureAwait(false) is { Length: > 0 } userTimeZone)
        {
            return new(name, text) { Details = [new(AgentMeetingPreview.UserTimeZoneDetailName, userTimeZone)] };
        }

        return new(name, text, display)
        {
            Details = entity?.Details,
            FinProject = entity?.FinProject
        };
    }

    private static JsonElement ToJsonElement(object value)
        =>
        value is JsonElement element ? element.Clone() : JsonSerializer.SerializeToElement(value, value.GetType());
}
