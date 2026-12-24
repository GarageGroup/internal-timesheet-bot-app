using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;

namespace GarageGroup.Internal.Timesheet;

// OnceDate is the date a once request gets when the model has passed none. It is set when a confirmed request is created,
// so the request gets the date the user has seen on the card, not the date of the confirmation
internal sealed class AgentScheduledRequestPlugin(
    IAgentScheduledRequestStore store, long userId, long chatId, string locale, TimeZoneInfo timeZone, TimeProvider timeProvider,
    DateOnly? onceDate = null,
    int maxLength = AgentMessageOption.DefaultMaxScheduledRequestLength,
    int maxCount = AgentMessageOption.DefaultMaxScheduledRequestCount)
{
    internal const string PluginName = "Schedule";

    internal const string ListFunctionName = "list-scheduled-requests";

    internal const string CreateFunctionName = "create-scheduled-request";

    internal const string DeleteFunctionName = "delete-scheduled-request";

    internal const string ResumeFunctionName = "resume-scheduled-request";

    internal const string UpdateFunctionName = "update-scheduled-request";

    // The value of endDate that removes the last run date of a repeating request
    internal const string NoEndDate = "none";

    internal KernelPlugin CreatePlugin()
        =>
        KernelPluginFactory.CreateFromObject(this, PluginName);

    internal const string ZonePreviewName = "scheduleZone";

    internal const string DatePreviewName = "scheduleDate";

    internal DateTimeOffset Now
        =>
        timeProvider.GetUtcNow();

    internal AgentScheduledRequestPlugin WithTimeZone(TimeZoneInfo zone)
        =>
        new(store, userId, chatId, locale, zone, timeProvider, onceDate, maxLength, maxCount);

    internal AgentScheduledRequestPlugin WithOnceDate(DateOnly date)
        =>
        new(store, userId, chatId, locale, timeZone, timeProvider, date, maxLength, maxCount);

    [KernelFunction(ListFunctionName)]
    [Description("Lists the user's scheduled requests. Use the identifiers internally to manage requests.")]
    public async Task<string> ListAsync(CancellationToken cancellationToken)
    {
        var requests = await store.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Serialize(requests.Select(static request => new
        {
            request.Id,
            request.Text,
            Schedule = new
            {
                Kind = request.Schedule.Kind.ToString(),
                request.Schedule.Time,
                request.Schedule.TimeZoneId,
                request.Schedule.Date,
                DaysOfWeek = request.Schedule.DaysOfWeek.Select(static day => day.ToString()),
                request.Schedule.DayOfMonth,
                request.Schedule.EndDate
            },
            NextRunAt = request.NextRunAt is { } next
                ? TimeZoneInfo.ConvertTime(next, TimeZoneInfo.FindSystemTimeZoneById(request.Schedule.TimeZoneId))
                : (DateTimeOffset?)null,
            request.IsPaused
        }));
    }

    [KernelFunction(CreateFunctionName)]
    [Description("Creates a scheduled request that the user asks for in their own message.")]
    public async Task<string> CreateAsync(
        [Description("A complete standalone instruction for each run, within the scheduled request length limit in the system prompt")] string text,
        [Description("Local time in HH:mm, on the hour or half hour")] string time,
        CancellationToken cancellationToken,
        [Description("Once, Daily, Weekly or Monthly. Once if omitted")] string? kind = null,
        [Description("Date in yyyy-MM-dd for Once. Today if omitted")] string? date = null,
        [Description("English day names for Weekly")] string[]? daysOfWeek = null,
        [Description("Day 1 through 31 for Monthly")] int? dayOfMonth = null,
        [Description("Last local date in yyyy-MM-dd for repeating requests")] string? endDate = null,
        [Description("IANA time zone identifier, for example Europe/Berlin")] string? timeZone = null)
    {
        text = NormalizeText(text);
        var schedule = ParseSchedule(kind, time, date, daysOfWeek, dayOfMonth, endDate, timeZone);
        var now = timeProvider.GetUtcNow();
        var next = GetFirstRun(schedule, now);

        await store.AddAsync(new(AgentScheduledRequest.CreateId(), userId, chatId, text, schedule, now)
        {
            Locale = locale,
            NextRunAt = next
        }, cancellationToken, maxCount).ConfigureAwait(false);

        var local = TimeZoneInfo.ConvertTime(next, TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId));
        return FormattableString.Invariant($"The request was created. Its first run is at {local:yyyy-MM-dd HH:mm zzz} ({schedule.TimeZoneId}).");
    }

    [KernelFunction(UpdateFunctionName)]
    [Description("Changes a scheduled request by its identifier from the list. Pass only what changes.")]
    public async Task<string> UpdateAsync(
        string requestId,
        CancellationToken cancellationToken,
        [Description("A complete standalone instruction for each run, within the scheduled request length limit in the system prompt")] string? text = null,
        [Description("Once, Daily, Weekly or Monthly")] string? kind = null,
        [Description("Local time in HH:mm, on the hour or half hour")] string? time = null,
        [Description("Date in yyyy-MM-dd for Once")] string? date = null,
        [Description("English day names for Weekly")] string[]? daysOfWeek = null,
        [Description("Day 1 through 31 for Monthly")] int? dayOfMonth = null,
        [Description("Last local date in yyyy-MM-dd for repeating requests; none removes it")] string? endDate = null,
        [Description("IANA time zone identifier, for example Europe/Berlin")] string? timeZone = null)
    {
        var (request, updated) = await PrepareUpdateAsync(
            requestId, text, kind, time, date, daysOfWeek, dayOfMonth, endDate, timeZone, cancellationToken).ConfigureAwait(false);

        if (await store.UpdateAsync(updated, cancellationToken).ConfigureAwait(false) is false)
        {
            throw new InvalidOperationException(
                "The scheduled request has been changed or deleted in the meantime. Nothing has been changed. List the requests again.");
        }

        if (updated.NextRunAt is not { } next)
        {
            return "The request was changed. It is paused, so it has no next run.";
        }

        var local = TimeZoneInfo.ConvertTime(next, TimeZoneInfo.FindSystemTimeZoneById(updated.Schedule.TimeZoneId));
        return FormattableString.Invariant(
            $"The request was changed. Its next run is at {local:yyyy-MM-dd HH:mm zzz} ({updated.Schedule.TimeZoneId}).");
    }

    [KernelFunction(DeleteFunctionName)]
    [Description("Deletes a scheduled request by its identifier from the list.")]
    public async Task<string> DeleteAsync(string requestId, CancellationToken cancellationToken)
        =>
        await store.DeleteAsync(userId, requestId, cancellationToken).ConfigureAwait(false)
            ? "The scheduled request was deleted."
            : throw RequestNotFound();

    [KernelFunction(ResumeFunctionName)]
    [Description("Resumes a scheduled request by its identifier from the list.")]
    public async Task<string> ResumeAsync(string requestId, CancellationToken cancellationToken)
    {
        var request = await FindRequestAsync(requestId, cancellationToken).ConfigureAwait(false);
        var next = AgentScheduleCalculator.GetNextRun(request.Schedule, timeProvider.GetUtcNow());
        if (next is null)
        {
            _ = await DeleteAsync(requestId, cancellationToken).ConfigureAwait(false);
            return "The scheduled request had no future runs and was deleted.";
        }

        return await store.SetPausedAsync(userId, requestId, false, next, cancellationToken).ConfigureAwait(false)
            ? "The scheduled request was resumed."
            : throw RequestNotFound();
    }

    internal async ValueTask<AgentActionArgument[]> GetPreviewAsync(
        string function, IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken cancellationToken)
    {
        string? Read(string key) => arguments.TryGetValue(key, out var value) && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

        if (function is UpdateFunctionName)
        {
            var (old, updated) = await PrepareUpdateAsync(
                Read("requestId"), Read("text"), Read("kind"), Read("time"), Read("date"),
                arguments.TryGetValue("daysOfWeek", out var newDays) && newDays.ValueKind is not JsonValueKind.Null
                    ? newDays.Deserialize<string[]>()
                    : null,
                arguments.TryGetValue("dayOfMonth", out var newDay) && newDay.ValueKind is not JsonValueKind.Null
                    ? newDay.Deserialize<int>()
                    : null,
                Read("endDate"), Read("timeZone"), cancellationToken).ConfigureAwait(false);

            // The card shows the request as it is and, where a value changes, the old value struck out with the new one
            return [new("requestId", old.Id) { Details = GetPreview(old.Text, old.Schedule) }, .. GetPreview(updated.Text, updated.Schedule)];
        }

        string text;
        AgentSchedule schedule;
        if (function is CreateFunctionName)
        {
            text = NormalizeText(Read("text"));
            schedule = ParseSchedule(Read("kind"), Read("time"), Read("date"),
                arguments.TryGetValue("daysOfWeek", out var days) && days.ValueKind is not JsonValueKind.Null
                    ? days.Deserialize<string[]>()
                    : null,
                arguments.TryGetValue("dayOfMonth", out var day) && day.ValueKind is not JsonValueKind.Null
                    ? day.Deserialize<int>()
                    : null,
                Read("endDate"), Read("timeZone"));

            // A request that can never run is refused before the card is shown, not after the user has confirmed it
            _ = GetFirstRun(schedule, timeProvider.GetUtcNow());
        }
        else
        {
            var request = await FindRequestAsync(Read("requestId"), cancellationToken).ConfigureAwait(false);
            text = request.Text;
            schedule = request.Schedule;
        }

        return GetPreview(text, schedule);
    }

    private static AgentActionArgument[] GetPreview(string text, AgentSchedule schedule)
    {
        var preview = new List<AgentActionArgument>
        {
            new("requestText", text),
            new("scheduleKind", schedule.Kind.ToString().ToLowerInvariant()),
            new("scheduleTime", schedule.Time.ToString("HH:mm", CultureInfo.InvariantCulture)),
            new(ZonePreviewName, schedule.TimeZoneId)
        };
        if (schedule.Date is { } date)
        {
            preview.Add(new(DatePreviewName, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        if (schedule.DaysOfWeek.Count > 0)
        {
            preview.Add(new("scheduleDays", string.Join(", ", schedule.DaysOfWeek.Select(static day => day.ToString().ToLowerInvariant()))));
        }

        if (schedule.DayOfMonth is { } dayOfMonth)
        {
            preview.Add(new("scheduleDay", dayOfMonth.ToString(CultureInfo.InvariantCulture)));
        }

        if (schedule.EndDate is { } endDate)
        {
            preview.Add(new("scheduleEnd", endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        return [.. preview];
    }

    // What is not passed stays as it is. Another kind of the schedule drops the date, the days of the week and the day
    // of the month of the old kind; the last run date stays while the request is still a repeating one
    private async ValueTask<(AgentScheduledRequest Task, AgentScheduledRequest Updated)> PrepareUpdateAsync(
        string? requestId, string? text, string? kind, string? time, string? date, string[]? days, int? day, string? endDate,
        string? zoneId, CancellationToken cancellationToken)
    {
        var request = await FindRequestAsync(requestId, cancellationToken).ConfigureAwait(false);
        var old = request.Schedule;

        var newKind = kind is null ? old.Kind : ParseKind(kind);
        var isKindKept = newKind == old.Kind;
        var isRepeating = newKind is not AgentScheduleKind.Once;
        var zone = zoneId is null ? TimeZoneInfo.FindSystemTimeZoneById(old.TimeZoneId) : ParseZone(zoneId);

        var newDate = ParseDate(date, "Date") ?? (isKindKept ? old.Date : null);
        if (newKind is AgentScheduleKind.Once && newDate is null)
        {
            newDate = GetToday(zone);
        }

        var schedule = Validate(new(newKind, time is null ? old.Time : ParseTime(time), zone.Id)
        {
            Date = newDate,
            DaysOfWeek = days?.Select(ParseDay).ToArray() ?? (isKindKept ? old.DaysOfWeek : []),
            DayOfMonth = day ?? (isKindKept ? old.DayOfMonth : null),
            EndDate = string.Equals(endDate, NoEndDate, StringComparison.OrdinalIgnoreCase)
                ? null
                : ParseDate(endDate, "EndDate") ?? (isRepeating ? old.EndDate : null)
        });

        var newText = text is null ? request.Text : NormalizeText(text);
        if (string.Equals(newText, request.Text, StringComparison.Ordinal) && GetPreview(newText, schedule).SequenceEqual(GetPreview(request.Text, old)))
        {
            throw new InvalidOperationException("The request already has these values. Nothing has been changed.");
        }

        // A paused request has no next run until it is resumed, but its new schedule must still have one
        var next = GetFirstRun(schedule, timeProvider.GetUtcNow());
        return (request, request with { Text = newText, Schedule = schedule, NextRunAt = request.IsPaused ? null : next });
    }

    private AgentSchedule ParseSchedule(string? kind, string? time, string? date, string[]? days, int? day, string? endDate, string? zoneId)
    {
        // A request is a single run unless the user has asked to repeat it
        var parsedKind = kind is null ? AgentScheduleKind.Once : ParseKind(kind);
        var parsedTime = ParseTime(time);
        var zone = zoneId is null ? timeZone : ParseZone(zoneId);

        // A once request without a date runs today in the time zone of the request
        var parsedDate = ParseDate(date, "Date");
        if (parsedKind is AgentScheduleKind.Once && parsedDate is null)
        {
            parsedDate = onceDate ?? GetToday(zone);
        }

        return Validate(new(parsedKind, parsedTime, zone.Id)
        {
            Date = parsedDate,
            DaysOfWeek = days?.Select(ParseDay).ToArray() ?? [],
            DayOfMonth = day,
            EndDate = ParseDate(endDate, "EndDate")
        });
    }

    private DateOnly GetToday(TimeZoneInfo zone)
        =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), zone).DateTime);

    private static AgentSchedule Validate(AgentSchedule schedule)
        =>
        AgentScheduleValidator.GetError(schedule) is { } error ? throw new InvalidOperationException(error) : schedule;

    private static AgentScheduleKind ParseKind(string kind)
        =>
        Enum.GetNames<AgentScheduleKind>().Contains(kind, StringComparer.OrdinalIgnoreCase) && Enum.TryParse<AgentScheduleKind>(kind, true, out var parsed)
            ? parsed
            : throw new InvalidOperationException("Kind must be Once, Daily, Weekly or Monthly.");

    private static TimeOnly ParseTime(string? time)
        =>
        TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : throw new InvalidOperationException("Time must be in HH:mm format.");

    private static TimeZoneInfo ParseZone(string zoneId)
        =>
        TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone)
            ? zone
            : throw new InvalidOperationException("TimeZone must be a recognized IANA time zone identifier, for example Europe/Berlin.");

    // The model gets the local time of the request, so it can tell the user why the request is not created
    private static DateTimeOffset GetFirstRun(AgentSchedule schedule, DateTimeOffset now)
    {
        if (AgentScheduleCalculator.GetNextRun(schedule, now) is { } next)
        {
            return next;
        }

        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId));
        throw new InvalidOperationException(FormattableString.Invariant(
            $"The schedule has no future run: its date and time have already passed. It is {local:yyyy-MM-dd HH:mm} now in {schedule.TimeZoneId}. Nothing has been created. Tell the user and ask for another time or date."));
    }

    private async ValueTask<AgentScheduledRequest> FindRequestAsync(string? requestId, CancellationToken cancellationToken)
    {
        var requests = await store.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        return requests.FirstOrDefault(request => request.Id == requestId) ?? throw RequestNotFound();
    }

    private static InvalidOperationException RequestNotFound()
        =>
        new("The user has no scheduled request with this identifier.");

    private string NormalizeText(string? text)
        =>
        AgentUserRulePlugin.Normalize(text) switch
        {
            { Length: 0 } => throw new InvalidOperationException("The request text is empty."),
            { Length: var length } when length > maxLength =>
                throw new InvalidOperationException($"The request text is longer than {maxLength} characters."),
            var normalized => normalized
        };

    private static DateOnly? ParseDate(string? value, string name)
        =>
        value is null ? null :
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new InvalidOperationException($"{name} must be in yyyy-MM-dd format.");

    private static DayOfWeek ParseDay(string day)
        =>
        Enum.GetNames<DayOfWeek>().Contains(day, StringComparer.OrdinalIgnoreCase) && Enum.TryParse<DayOfWeek>(day, true, out var parsed)
            ? parsed
            : throw new InvalidOperationException("DaysOfWeek must contain English day names.");
}
