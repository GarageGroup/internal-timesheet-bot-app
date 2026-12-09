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

// OnceDate is the date a once task gets when the model has passed none. It is set when a confirmed task is created,
// so the task gets the date the user has seen on the card, not the date of the confirmation
internal sealed class AgentScheduledTaskPlugin(
    IAgentScheduledTaskStore store, long userId, long chatId, string locale, TimeZoneInfo timeZone, TimeProvider timeProvider,
    DateOnly? onceDate = null)
{
    internal const string PluginName = "Schedule";

    internal const string ListFunctionName = "list-scheduled-tasks";

    internal const string CreateFunctionName = "create-scheduled-task";

    internal const string DeleteFunctionName = "delete-scheduled-task";

    internal const string ResumeFunctionName = "resume-scheduled-task";

    internal const string UpdateFunctionName = "update-scheduled-task";

    // The value of endDate that removes the last run date of a repeating task
    internal const string NoEndDate = "none";

    internal KernelPlugin CreatePlugin()
        =>
        KernelPluginFactory.CreateFromObject(this, PluginName);

    internal const string ZonePreviewName = "scheduleZone";

    internal const string DatePreviewName = "scheduleDate";

    internal DateTimeOffset Now
        =>
        timeProvider.GetUtcNow();

    internal AgentScheduledTaskPlugin WithTimeZone(TimeZoneInfo zone)
        =>
        new(store, userId, chatId, locale, zone, timeProvider, onceDate);

    internal AgentScheduledTaskPlugin WithOnceDate(DateOnly date)
        =>
        new(store, userId, chatId, locale, timeZone, timeProvider, date);

    [KernelFunction(ListFunctionName)]
    [Description("Lists the user's scheduled tasks. Use the identifiers internally to manage tasks.")]
    public async Task<string> ListAsync(CancellationToken cancellationToken)
    {
        var tasks = await store.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Serialize(tasks.Select(static task => new
        {
            task.Id,
            task.Text,
            Schedule = new
            {
                Kind = task.Schedule.Kind.ToString(),
                task.Schedule.Time,
                task.Schedule.TimeZoneId,
                task.Schedule.Date,
                DaysOfWeek = task.Schedule.DaysOfWeek.Select(static day => day.ToString()),
                task.Schedule.DayOfMonth,
                task.Schedule.EndDate
            },
            NextRunAt = task.NextRunAt is { } next
                ? TimeZoneInfo.ConvertTime(next, TimeZoneInfo.FindSystemTimeZoneById(task.Schedule.TimeZoneId))
                : (DateTimeOffset?)null,
            task.IsPaused
        }));
    }

    [KernelFunction(CreateFunctionName)]
    [Description("Creates a scheduled task requested in the user's own message.")]
    public async Task<string> CreateAsync(
        [Description("A complete standalone instruction for each run, at most 500 characters")] string text,
        [Description("Local time in HH:mm, on the hour or half hour")] string time,
        CancellationToken cancellationToken,
        [Description("Once, Daily, Weekly or Monthly. Once if omitted")] string? kind = null,
        [Description("Date in yyyy-MM-dd for Once. Today if omitted")] string? date = null,
        [Description("English day names for Weekly")] string[]? daysOfWeek = null,
        [Description("Day 1 through 31 for Monthly")] int? dayOfMonth = null,
        [Description("Last local date in yyyy-MM-dd for repeating tasks")] string? endDate = null,
        [Description("IANA time zone identifier, for example Europe/Berlin")] string? timeZone = null)
    {
        text = NormalizeText(text);
        var schedule = ParseSchedule(kind, time, date, daysOfWeek, dayOfMonth, endDate, timeZone);
        var now = timeProvider.GetUtcNow();
        var next = GetFirstRun(schedule, now);

        await store.AddAsync(new(AgentScheduledTask.CreateId(), userId, chatId, text, schedule, now)
        {
            Locale = locale,
            NextRunAt = next
        }, cancellationToken).ConfigureAwait(false);

        var local = TimeZoneInfo.ConvertTime(next, TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId));
        return FormattableString.Invariant($"The task was created. Its first run is at {local:yyyy-MM-dd HH:mm zzz} ({schedule.TimeZoneId}).");
    }

    [KernelFunction(UpdateFunctionName)]
    [Description("Changes a scheduled task by its identifier from the list. Pass only what changes.")]
    public async Task<string> UpdateAsync(
        string taskId,
        CancellationToken cancellationToken,
        [Description("A complete standalone instruction for each run, at most 500 characters")] string? text = null,
        [Description("Once, Daily, Weekly or Monthly")] string? kind = null,
        [Description("Local time in HH:mm, on the hour or half hour")] string? time = null,
        [Description("Date in yyyy-MM-dd for Once")] string? date = null,
        [Description("English day names for Weekly")] string[]? daysOfWeek = null,
        [Description("Day 1 through 31 for Monthly")] int? dayOfMonth = null,
        [Description("Last local date in yyyy-MM-dd for repeating tasks; none removes it")] string? endDate = null,
        [Description("IANA time zone identifier, for example Europe/Berlin")] string? timeZone = null)
    {
        var (task, updated) = await PrepareUpdateAsync(
            taskId, text, kind, time, date, daysOfWeek, dayOfMonth, endDate, timeZone, cancellationToken).ConfigureAwait(false);

        if (await store.UpdateAsync(updated, cancellationToken).ConfigureAwait(false) is false)
        {
            throw new InvalidOperationException(
                "The scheduled task has been changed or deleted in the meantime. Nothing has been changed. List the tasks again.");
        }

        if (updated.NextRunAt is not { } next)
        {
            return "The task was changed. It is paused, so it has no next run.";
        }

        var local = TimeZoneInfo.ConvertTime(next, TimeZoneInfo.FindSystemTimeZoneById(updated.Schedule.TimeZoneId));
        return FormattableString.Invariant(
            $"The task was changed. Its next run is at {local:yyyy-MM-dd HH:mm zzz} ({updated.Schedule.TimeZoneId}).");
    }

    [KernelFunction(DeleteFunctionName)]
    [Description("Deletes a scheduled task by its identifier from the list.")]
    public async Task<string> DeleteAsync(string taskId, CancellationToken cancellationToken)
        =>
        await store.DeleteAsync(userId, taskId, cancellationToken).ConfigureAwait(false)
            ? "The scheduled task was deleted."
            : throw TaskNotFound();

    [KernelFunction(ResumeFunctionName)]
    [Description("Resumes a scheduled task by its identifier from the list.")]
    public async Task<string> ResumeAsync(string taskId, CancellationToken cancellationToken)
    {
        var task = await FindTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
        var next = AgentScheduleCalculator.GetNextRun(task.Schedule, timeProvider.GetUtcNow());
        if (next is null)
        {
            _ = await DeleteAsync(taskId, cancellationToken).ConfigureAwait(false);
            return "The scheduled task had no future runs and was deleted.";
        }

        return await store.SetPausedAsync(userId, taskId, false, next, cancellationToken).ConfigureAwait(false)
            ? "The scheduled task was resumed."
            : throw TaskNotFound();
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
                Read("taskId"), Read("text"), Read("kind"), Read("time"), Read("date"),
                arguments.TryGetValue("daysOfWeek", out var newDays) && newDays.ValueKind is not JsonValueKind.Null
                    ? newDays.Deserialize<string[]>()
                    : null,
                arguments.TryGetValue("dayOfMonth", out var newDay) && newDay.ValueKind is not JsonValueKind.Null
                    ? newDay.Deserialize<int>()
                    : null,
                Read("endDate"), Read("timeZone"), cancellationToken).ConfigureAwait(false);

            // The card shows the task as it is and, where a value changes, the old value struck out with the new one
            return [new("taskId", old.Id) { Details = GetPreview(old.Text, old.Schedule) }, .. GetPreview(updated.Text, updated.Schedule)];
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

            // A task that can never run is refused before the card is shown, not after the user has confirmed it
            _ = GetFirstRun(schedule, timeProvider.GetUtcNow());
        }
        else
        {
            var task = await FindTaskAsync(Read("taskId"), cancellationToken).ConfigureAwait(false);
            text = task.Text;
            schedule = task.Schedule;
        }

        return GetPreview(text, schedule);
    }

    private static AgentActionArgument[] GetPreview(string text, AgentSchedule schedule)
    {
        var preview = new List<AgentActionArgument>
        {
            new("taskText", text),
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
    // of the month of the old kind; the last run date stays while the task is still a repeating one
    private async ValueTask<(AgentScheduledTask Task, AgentScheduledTask Updated)> PrepareUpdateAsync(
        string? taskId, string? text, string? kind, string? time, string? date, string[]? days, int? day, string? endDate,
        string? zoneId, CancellationToken cancellationToken)
    {
        var task = await FindTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
        var old = task.Schedule;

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

        var newText = text is null ? task.Text : NormalizeText(text);
        if (string.Equals(newText, task.Text, StringComparison.Ordinal) && GetPreview(newText, schedule).SequenceEqual(GetPreview(task.Text, old)))
        {
            throw new InvalidOperationException("The task already has these values. Nothing has been changed.");
        }

        // A paused task has no next run until it is resumed, but its new schedule must still have one
        var next = GetFirstRun(schedule, timeProvider.GetUtcNow());
        return (task, task with { Text = newText, Schedule = schedule, NextRunAt = task.IsPaused ? null : next });
    }

    private AgentSchedule ParseSchedule(string? kind, string? time, string? date, string[]? days, int? day, string? endDate, string? zoneId)
    {
        // A task is a single run unless the user has asked to repeat it
        var parsedKind = kind is null ? AgentScheduleKind.Once : ParseKind(kind);
        var parsedTime = ParseTime(time);
        var zone = zoneId is null ? timeZone : ParseZone(zoneId);

        // A once task without a date runs today in the time zone of the task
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

    // The model gets the local time of the task, so it can tell the user why the task is not created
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

    private async ValueTask<AgentScheduledTask> FindTaskAsync(string? taskId, CancellationToken cancellationToken)
    {
        var tasks = await store.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        return tasks.FirstOrDefault(task => task.Id == taskId) ?? throw TaskNotFound();
    }

    private static InvalidOperationException TaskNotFound()
        =>
        new("The user has no scheduled task with this identifier.");

    private static string NormalizeText(string? text)
        =>
        AgentUserRulePlugin.Normalize(text) switch
        {
            { Length: 0 } => throw new InvalidOperationException("The task text is empty."),
            { Length: > 500 } => throw new InvalidOperationException("The task text is longer than 500 characters."),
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
