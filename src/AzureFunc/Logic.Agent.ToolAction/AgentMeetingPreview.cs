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
        new(["start", "end", "repeat", "repeatDays", "repeatInterval", "repeatUntil", "repeatCount"], StringComparer.Ordinal);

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

        result.Add(new(isSeries ? SeriesStartName : DateName, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        result.Add(new(TimeName, FormatTime(start, end) + FormatZone(values.GetValueOrDefault("start"))));

        if (isSeries)
        {
            result.Add(new(RepeatName, DescribeRepeat(repeat!, values, localizer)));
            result.AddRange(arguments.Where(static argument => argument.Name is "repeatUntil" or "repeatCount"));
        }

        result.AddRange(arguments.Where(static argument => argument.Name is not "subject" && MergedNames.Contains(argument.Name) is false));
        return [.. result];
    }

    private const string MeetingIdName = "meetingId";

    private const string UpdateFunctionName = "update_meeting";

    internal static bool IsChange(string functionName)
        =>
        functionName is UpdateFunctionName or "cancel_meeting" or "respond_meeting";

    // A change of a meeting is shown like a change of a time entry: the fields of the meeting with the old value of a changed one
    // struck out. The meeting and its new time are shown by the date and the time of day, the same rows the old meeting has.
    // The start and the title the server finds the meeting by are shown only when the meeting itself is not known
    internal static AgentActionArgument[] TransformChange(string functionName, AgentActionArgument[] arguments)
    {
        var meeting = Array.Find(arguments, static argument => argument.Name is MeetingIdName);
        var oldValues = (meeting?.Details ?? []).ToDictionary(static detail => detail.Name, static detail => detail.Value, StringComparer.Ordinal);

        var hasOld = TryParseLocal(oldValues.GetValueOrDefault("start"), out var oldStart) &
            TryParseLocal(oldValues.GetValueOrDefault("end"), out var oldEnd);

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
                result.Add(meeting with { Details = TransformDetails(functionName, details, hasOld, oldStart, oldEnd) });
                continue;
            }

            if (argument.Name is not ("start" or "end" or "startTime" or "endTime"))
            {
                result.Add(argument);
            }
        }

        result.AddRange(TransformNewTime(arguments, hasOld, oldStart, oldEnd));
        return [.. result];
    }

    // The old meeting: its title, date and time and, for a change, the fields a change can give other values
    private static AgentActionArgument[] TransformDetails(
        string functionName, AgentActionArgument[] details, bool hasOld, DateTime oldStart, DateTime oldEnd)
    {
        var result = new List<AgentActionArgument>();
        result.AddRange(details.Where(static detail => detail.Name is "subject"));

        if (hasOld && oldStart.Date == oldEnd.Date)
        {
            result.Add(new(DateName, oldStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            result.Add(new(TimeName, FormatTime(oldStart, oldEnd)));
        }
        else
        {
            result.AddRange(details.Where(static detail => detail.Name is "start" or "end"));
        }

        // A cancellation and an answer to an invitation change nothing of the meeting: its title and time are enough
        if (functionName is UpdateFunctionName)
        {
            result.AddRange(details.Where(static detail => detail.Name is not ("subject" or "start" or "end")));
        }

        return [.. result];
    }

    // The new date and time of the meeting. A new start without an end keeps the duration, as the calendar does
    private static IEnumerable<AgentActionArgument> TransformNewTime(AgentActionArgument[] arguments, bool hasOld, DateTime oldStart, DateTime oldEnd)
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

            // A time in a time zone the user named is shown with that zone: the meeting is set in it, not in the user's zone
            var zone = FormatZone(string.IsNullOrWhiteSpace(newStartText) ? newEndText : newStartText);
            return
            [
                new(DateName, start.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new(TimeName, (end is null ? start.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : FormatTime(start.Value, end.Value)) + zone)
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

        var startOfDay = DateTime.MinValue + startTime.Value;
        return [new(TimeName, endTime is null ? startOfDay.ToString("HH:mm", CultureInfo.InvariantCulture) : FormatTime(startOfDay, DateTime.MinValue + endTime.Value))];
    }

    private static string FormatTime(DateTime start, DateTime end)
        =>
        start.ToString("HH:mm", CultureInfo.InvariantCulture) + "–" + end.ToString("HH:mm", CultureInfo.InvariantCulture);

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
