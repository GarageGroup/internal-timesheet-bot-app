using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;

namespace GarageGroup.Internal.Timesheet;

using static AgentToolActionResource;

// A meeting is confirmed by the date, the time and the repetition as people say them,
// not by the start and the end of its first occurrence as the calendar function takes them
internal static partial class AgentMeetingPreview
{
    internal const string FunctionName = "create_meeting";

    private const string DateName = "date";

    private const string SeriesStartName = "seriesStart";

    private const string TimeName = "time";

    private const string RepeatName = "repeat";

    private static readonly HashSet<string> MergedNames =
        new(["start", "end", TimeZoneName, "repeat", "repeatDays", "repeatInterval", "repeatWeekOfMonth", "repeatUntil", "repeatCount"], StringComparer.Ordinal);

    private const string TimeZoneName = "timeZone";

    internal static AgentActionArgument[] Transform(AgentActionArgument[] arguments, IStringLocalizer localizer)
    {
        var values = arguments.ToDictionary(static argument => argument.Name, static argument => argument.Value, StringComparer.Ordinal);

        if (TryParseLocal(values.GetValueOrDefault("start"), out var start) is false ||
            TryParseLocal(values.GetValueOrDefault("end"), out var end) is false ||
            start.Date != end.Date)
        {
            // A meeting over several days is shown with its start and end as they are
            return arguments;
        }

        var repeat = values.GetValueOrDefault("repeat")?.Trim().ToLowerInvariant();
        var isSeries = string.IsNullOrEmpty(repeat) is false;

        var result = new List<AgentActionArgument>();
        result.AddRange(arguments.Where(static argument => argument.Name is "subject"));

        var shown = InUserTime(start, end, arguments, values.GetValueOrDefault("start"), userOffset: null, localizer);
        result.Add(new(isSeries ? SeriesStartName : DateName, shown.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        result.Add(new(TimeName, FormatTime(shown.Start, shown.End!.Value) + shown.Suffix));

        if (isSeries)
        {
            result.Add(new(RepeatName, DescribeRepeat(repeat!, values, localizer)));
            result.AddRange(arguments.Where(static argument => argument.Name is "repeatUntil" or "repeatCount"));
        }

        result.AddRange(arguments.Where(static argument => argument.Name is not "subject" && MergedNames.Contains(argument.Name) is false));
        return [.. result];
    }

    private const string MeetingIdName = "meetingId";

    private static readonly HashSet<string> SeriesNames =
        new([RepeatName, "repeatDays", "repeatInterval", "repeatWeekOfMonth", "repeatUntil", "repeatCount"], StringComparer.Ordinal);

    // The old rule of a series, when get_meeting gave it: the rule as one row and its end.
    // A new end by a date replaces an end by a number of meetings and back, so the other one is not shown
    private static IEnumerable<AgentActionArgument> TransformOldRepeat(
        AgentActionArgument[] details, AgentActionArgument[] arguments, IStringLocalizer localizer)
    {
        var values = details.ToDictionary(static detail => detail.Name, static detail => detail.Value, StringComparer.Ordinal);

        var repeat = values.GetValueOrDefault(RepeatName)?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(repeat))
        {
            yield break;
        }

        yield return new(RepeatName, DescribeRepeat(repeat, values, localizer));

        var hasNewUntil = Array.Exists(arguments, static argument => argument.Name is "repeatUntil");
        var hasNewCount = Array.Exists(arguments, static argument => argument.Name is "repeatCount");

        foreach (var detail in details.Where(static detail => detail.Name is "repeatUntil" or "repeatCount"))
        {
            if (detail.Name is "repeatUntil" && hasNewCount && hasNewUntil is false ||
                detail.Name is "repeatCount" && hasNewUntil && hasNewCount is false)
            {
                continue;
            }

            yield return detail;
        }
    }

    private const string UpdateFunctionName = "update_meeting";

    // A meeting the bot has not seen, for example after a restart, is still shown by the start and the title the model
    // passed to find it: they are its old values, and the long id is not shown
    private static AgentActionArgument[] WithMeetingFromSearchKeys(AgentActionArgument[] arguments)
    {
        var index = Array.FindIndex(arguments, static argument => argument.Name is MeetingIdName);
        if (index < 0 || arguments[index].Details is { Length: > 0 } || string.IsNullOrWhiteSpace(arguments[index].Display) is false)
        {
            return arguments;
        }

        var details = new List<AgentActionArgument>();
        if (Array.Find(arguments, static argument => argument.Name is "meetingSubject") is { Value: { Length: > 0 } subject })
        {
            details.Add(new("subject", subject.Trim()));
        }

        if (Array.Find(arguments, static argument => argument.Name is "meetingStart") is { Value: { Length: > 0 } start })
        {
            details.Add(new("start", start.Trim()));
        }

        if (details.Count is 0)
        {
            return arguments;
        }

        var result = (AgentActionArgument[])arguments.Clone();
        result[index] = arguments[index] with { Details = [.. details] };
        return result;
    }

    internal static bool IsChange(string functionName)
        =>
        functionName is UpdateFunctionName or "cancel_meeting" or "respond_meeting";

    // A change of a meeting is shown like a change of a time entry: the fields of the meeting with the old value of a changed one
    // struck out. The meeting and its new time are shown by the date and the time of day, the same rows the old meeting has.
    // The start and the title the server finds the meeting by are shown only when the meeting itself is not known
    internal static AgentActionArgument[] TransformChange(string functionName, AgentActionArgument[] arguments, IStringLocalizer localizer)
    {
        arguments = WithMeetingFromSearchKeys(arguments);
        var meeting = Array.Find(arguments, static argument => argument.Name is MeetingIdName);
        var oldValues = (meeting?.Details ?? []).ToDictionary(static detail => detail.Name, static detail => detail.Value, StringComparer.Ordinal);

        var hasOldStart = TryParseLocal(oldValues.GetValueOrDefault("start"), out var oldStart);
        var hasOld = hasOldStart & TryParseLocal(oldValues.GetValueOrDefault("end"), out var oldEnd);

        var isMeetingKnown = meeting is not null && (meeting.Details is { Length: > 0 } || string.IsNullOrWhiteSpace(meeting.Display) is false);

        var result = new List<AgentActionArgument>();
        foreach (var argument in arguments)
        {
            if (argument.Name is "meetingStart" or "meetingSubject" && isMeetingKnown)
            {
                continue;
            }

            if (ReferenceEquals(argument, meeting) && meeting.Details is { Length: > 0 } details)
            {
                result.Add(meeting with { Details = TransformDetails(functionName, details, arguments, hasOld, hasOldStart, oldStart, oldEnd, localizer) });
                continue;
            }

            if (argument.Name is not ("start" or "end" or "startTime" or "endTime" or TimeZoneName or RepeatName or "repeatDays" or "repeatInterval" or "repeatWeekOfMonth"))
            {
                result.Add(argument);
            }
        }

        result.AddRange(TransformNewTime(arguments, hasOld, oldStart, oldEnd, FindOffset(oldValues.GetValueOrDefault("start")), localizer));
        result.AddRange(TransformNewRepeat(arguments, oldValues, localizer));
        return [.. result];
    }

    // New days or interval of a series are shown as its whole new rule, the same row as the old rule.
    // Without the old rule the type of the series is not known, and the values are shown as they are
    private static IEnumerable<AgentActionArgument> TransformNewRepeat(
        AgentActionArgument[] arguments, Dictionary<string, string> oldValues, IStringLocalizer localizer)
    {
        var changes = arguments.Where(static argument => argument.Name is RepeatName or "repeatDays" or "repeatInterval" or "repeatWeekOfMonth").ToArray();
        if (changes.Length is 0)
        {
            return [];
        }

        var newRepeat = Array.Find(changes, static change => change.Name is RepeatName)?.Value.Trim().ToLowerInvariant();

        // A week of the month alone makes a monthly series on a day of the week, as the calendar does
        if (string.IsNullOrEmpty(newRepeat) && Array.Exists(changes, static change => change.Name is "repeatWeekOfMonth"))
        {
            newRepeat = "monthly";
        }
        var repeat = string.IsNullOrEmpty(newRepeat) ? oldValues.GetValueOrDefault(RepeatName)?.Trim().ToLowerInvariant() : newRepeat;
        if (string.IsNullOrEmpty(repeat))
        {
            return changes;
        }

        // Another type of repetition starts a new rule: every 1 unless an interval is passed
        var values = new Dictionary<string, string>(oldValues, StringComparer.Ordinal);
        if (string.IsNullOrEmpty(newRepeat) is false)
        {
            values.Remove("repeatInterval");
            values.Remove("repeatWeekOfMonth");
        }

        foreach (var change in changes)
        {
            values[change.Name] = change.Value;
        }

        return [new(RepeatName, DescribeRepeat(repeat, values, localizer))];
    }

    // The old meeting: its title, date and time and, for a change, the fields a change can give other values
    private static AgentActionArgument[] TransformDetails(
        string functionName, AgentActionArgument[] details, AgentActionArgument[] arguments, bool hasOld, bool hasOldStart, DateTime oldStart, DateTime oldEnd,
        IStringLocalizer localizer)
    {
        var result = new List<AgentActionArgument>();
        result.AddRange(details.Where(static detail => detail.Name is "subject"));

        if (hasOld && oldStart.Date == oldEnd.Date)
        {
            result.Add(new(DateName, oldStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            result.Add(new(TimeName, FormatTime(oldStart, oldEnd)));
        }
        else if (hasOld is false && hasOldStart && details.Any(static detail => detail.Name is "end") is false)
        {
            // Only the start is known: the meeting was found by its start and title
            result.Add(new(DateName, oldStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            result.Add(new(TimeName, oldStart.ToString("HH:mm", CultureInfo.InvariantCulture)));
        }
        else
        {
            result.AddRange(details.Where(static detail => detail.Name is "start" or "end"));
        }

        // A cancellation and an answer to an invitation change nothing of the meeting: its title and time are enough
        if (functionName is UpdateFunctionName)
        {
            result.AddRange(details.Where(static detail => detail.Name is not ("subject" or "start" or "end") && SeriesNames.Contains(detail.Name) is false));
            result.AddRange(TransformOldRepeat(details, arguments, localizer));
        }

        return [.. result];
    }

    // The new date and time of the meeting. A new start without an end keeps the duration, as the calendar does
    private static IEnumerable<AgentActionArgument> TransformNewTime(
        AgentActionArgument[] arguments, bool hasOld, DateTime oldStart, DateTime oldEnd, TimeSpan? userOffset, IStringLocalizer localizer)
    {
        var values = arguments.ToDictionary(static argument => argument.Name, static argument => argument.Value, StringComparer.Ordinal);
        var duration = hasOld ? oldEnd - oldStart : (TimeSpan?)null;

        var newStartText = values.GetValueOrDefault("start");
        var newEndText = values.GetValueOrDefault("end");

        if (string.IsNullOrWhiteSpace(newStartText) is false || string.IsNullOrWhiteSpace(newEndText) is false)
        {
            DateTime? start = TryParseLocal(newStartText, out var parsedStart) ? parsedStart : hasOld && string.IsNullOrWhiteSpace(newStartText) ? oldStart : null;
            DateTime? end = TryParseLocal(newEndText, out var parsedEnd) ? parsedEnd : start + duration;

            if (start is null || string.IsNullOrWhiteSpace(newEndText) is false && end is null)
            {
                return arguments.Where(static argument => argument.Name is "start" or "end");
            }

            if (end is not null && end.Value.Date != start.Value.Date)
            {
                return arguments.Where(static argument => argument.Name is "start" or "end");
            }

            // A time in a time zone the user named is shown in the user's time, the same as the old time, with the named time in brackets
            var shown = InUserTime(
                start.Value, end, arguments, string.IsNullOrWhiteSpace(newStartText) ? newEndText : newStartText, userOffset, localizer);
            return
            [
                new(DateName, shown.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new(TimeName, (shown.End is null ? shown.Start.ToString("HH:mm", CultureInfo.InvariantCulture) : FormatTime(shown.Start, shown.End.Value)) + shown.Suffix)
            ];
        }

        var newStartTime = values.GetValueOrDefault("startTime");
        var newEndTime = values.GetValueOrDefault("endTime");

        if (string.IsNullOrWhiteSpace(newStartTime) && string.IsNullOrWhiteSpace(newEndTime))
        {
            return [];
        }

        // A series keeps its days: only the time of day changes
        TimeSpan? startTime = TryParseTime(newStartTime, out var parsedStartTime) ? parsedStartTime : hasOld && string.IsNullOrWhiteSpace(newStartTime) ? oldStart.TimeOfDay : null;
        TimeSpan? endTime = TryParseTime(newEndTime, out var parsedEndTime) ? parsedEndTime : startTime + duration;

        if (startTime is null)
        {
            return arguments.Where(static argument => argument.Name is "startTime" or "endTime");
        }

        // The time of day of a series is converted on the date of the meeting being changed
        var day = hasOld ? oldStart.Date : DateTime.Today;
        var seriesShown = InUserTime(day + startTime.Value, endTime is null ? null : day + endTime.Value, arguments, null, userOffset, localizer);
        return [new(TimeName, (seriesShown.End is null ? seriesShown.Start.ToString("HH:mm", CultureInfo.InvariantCulture) : FormatTime(seriesShown.Start, seriesShown.End.Value)) + seriesShown.Suffix)];
    }

    internal const string UserTimeZoneDetailName = "userTimeZone";

    private readonly record struct ShownTime(DateTime Start, DateTime? End, string Suffix);

    // A time in a time zone the user named: the time of the user with the named time in brackets,
    // "11:30–12:00 (12:30–13:00 по UTC+3)". When the time zone of the user is not known, the named time with its zone
    private static ShownTime InUserTime(
        DateTime start, DateTime? end, AgentActionArgument[] arguments, string? rawStart, TimeSpan? userOffset, IStringLocalizer localizer)
    {
        var timeZone = Array.Find(arguments, static argument => argument.Name is TimeZoneName);
        if (string.IsNullOrWhiteSpace(timeZone?.Value) ||
            TimeZoneInfo.TryFindSystemTimeZoneById(timeZone.Value.Trim(), out var namedZone) is false)
        {
            return new(start, end, FormatZone(rawStart));
        }

        var zoneLabel = FormatZone(timeZone.Value, null, start);

        DateTime startUtc;
        try
        {
            startUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(start, DateTimeKind.Unspecified), namedZone);
        }
        catch (ArgumentException)
        {
            // A time the clocks skip in that zone
            return new(start, end, zoneLabel);
        }

        var userZoneId = timeZone.Details?.FirstOrDefault(static detail => detail.Name is UserTimeZoneDetailName)?.Value;
        var offset = TimeZoneInfo.TryFindSystemTimeZoneById(userZoneId ?? string.Empty, out var userZone) ? userZone.GetUtcOffset(startUtc) : userOffset;
        if (offset is null)
        {
            return new(start, end, zoneLabel);
        }

        var userStart = startUtc + offset.Value;
        var namedTime = end is null ? start.ToString("HH:mm", CultureInfo.InvariantCulture) : FormatTime(start, end.Value);
        var format = Find(localizer, TimeInZoneName) ?? "{0} {1}";

        return new(
            userStart,
            end is null ? null : userStart + (end.Value - start),
            " (" + string.Format(CultureInfo.InvariantCulture, format, namedTime, zoneLabel.Trim().Trim('(', ')')) + ")");
    }

    // The offset of a time the calendar gave: the time zone of the user on that date
    private static TimeSpan? FindOffset(string? value)
        =>
        string.IsNullOrWhiteSpace(value) || OffsetRegex().IsMatch(value.Trim()) is false ||
        DateTimeOffset.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) is false
            ? null
            : parsed.Offset;

    private const string TimeInZoneName = "TimeInZone";

    private static string FormatTime(DateTime start, DateTime end)
        =>
        start.ToString("HH:mm", CultureInfo.InvariantCulture) + "–" + end.ToString("HH:mm", CultureInfo.InvariantCulture);

    // The time zone the user named: its offset on the date of the meeting, or the offset of the time itself.
    // Empty for the time zone of the user
    internal static string FormatZone(string? timeZone, string? value, DateTime date)
    {
        if (string.IsNullOrWhiteSpace(timeZone) || TimeZoneInfo.TryFindSystemTimeZoneById(timeZone.Trim(), out var zone) is false)
        {
            return FormatZone(value);
        }

        var offset = zone.GetUtcOffset(date);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        offset = offset.Duration();

        return offset == TimeSpan.Zero
            ? " (UTC)"
            : $" (UTC{sign}{offset.Hours.ToString(CultureInfo.InvariantCulture)}{(offset.Minutes is 0 ? string.Empty : ":" + offset.Minutes.ToString("00", CultureInfo.InvariantCulture))})";
    }

    // " (UTC+3)" for a time passed with an offset, empty for a time without one, which is in the time zone of the user
    internal static string FormatZone(string? value)
    {
        var match = string.IsNullOrWhiteSpace(value) ? null : OffsetRegex().Match(value.Trim());
        if (match is not { Success: true })
        {
            return string.Empty;
        }

        if (match.Value is "Z" or "z")
        {
            return " (UTC)";
        }

        var sign = match.Groups["sign"].Value;
        var hours = int.Parse(match.Groups["hours"].Value, CultureInfo.InvariantCulture);
        var minutes = match.Groups["minutes"].Value;

        if (hours is 0 && minutes is "00")
        {
            return " (UTC)";
        }

        return $" (UTC{sign}{hours.ToString(CultureInfo.InvariantCulture)}{(minutes is "00" ? string.Empty : ":" + minutes)})";
    }

    [GeneratedRegex(@"(?<=T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?)(?:[Zz]|(?<sign>[+-])(?<hours>\d{2}):?(?<minutes>\d{2}))$", RegexOptions.CultureInvariant)]
    private static partial Regex OffsetRegex();

    private static bool TryParseTime(string? value, out TimeSpan time)
    {
        time = default;
        return string.IsNullOrWhiteSpace(value) is false &&
            TimeSpan.TryParseExact(value.Trim(), [@"hh\:mm", @"h\:mm", @"hh\:mm\:ss"], CultureInfo.InvariantCulture, out time);
    }

    // "Каждую неделю: понедельник, среда, пятница" or "Раз в 2 нед.: вторник"
    private static string DescribeRepeat(string repeat, Dictionary<string, string> values, IStringLocalizer localizer)
    {
        var interval = int.TryParse(values.GetValueOrDefault("repeatInterval"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 1;

        var text = interval > 1 && Find(localizer, RepeatIntervalPrefix + repeat) is string everyN
            ? string.Format(CultureInfo.CurrentCulture, everyN, interval)
            : Find(localizer, ValuePrefix + repeat) ?? repeat;

        var days = values.GetValueOrDefault("repeatDays");

        // "Каждый месяц: первая пятница"
        var weekOfMonth = values.GetValueOrDefault("repeatWeekOfMonth")?.Trim().ToLowerInvariant();
        if (repeat is "monthly" && string.IsNullOrWhiteSpace(weekOfMonth) is false && string.IsNullOrWhiteSpace(days) is false)
        {
            var day = days.Split(", ")[0].Trim().ToLowerInvariant();
            var week = Find(localizer, WeekOfMonthPrefix + weekOfMonth + "_" + (Find(localizer, GenderPrefix + day) ?? "m")) ??
                Find(localizer, WeekOfMonthPrefix + weekOfMonth) ?? weekOfMonth;

            return text + ": " + week + " " + (Find(localizer, ValuePrefix + day) ?? day);
        }

        if (repeat is not "weekly" || string.IsNullOrWhiteSpace(days))
        {
            return text;
        }

        return text + ": " + string.Join(", ", days.Split(", ").Select(day => Find(localizer, ValuePrefix + day.Trim().ToLowerInvariant()) ?? day));
    }

    // The time of day the model passed: the offset is the time zone of the user
    private static bool TryParseLocal(string? value, out DateTime local)
    {
        local = default;

        if (string.IsNullOrWhiteSpace(value) ||
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) is false)
        {
            return false;
        }

        // The clock time as written: with an offset it is the time in that offset, without one it is the value itself
        local = parsed.DateTime;
        return true;
    }

    private static string? Find(IStringLocalizer localizer, string name)
    {
        var resource = localizer[name];
        return resource.ResourceNotFound ? null : resource.Value;
    }
}
