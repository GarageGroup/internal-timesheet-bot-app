using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Localization;

namespace GarageGroup.Internal.Timesheet;

using static AgentToolActionResource;

// A meeting is confirmed by the date, the time and the repetition as people say them,
// not by the start and the end of its first occurrence as the calendar function takes them
internal static class AgentMeetingPreview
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
        result.Add(new(TimeName, start.ToString("HH:mm", CultureInfo.InvariantCulture) + "–" + end.ToString("HH:mm", CultureInfo.InvariantCulture)));

        if (isSeries)
        {
            result.Add(new(RepeatName, DescribeRepeat(repeat!, values, localizer)));
            result.AddRange(arguments.Where(static argument => argument.Name is "repeatUntil" or "repeatCount"));
        }

        result.AddRange(arguments.Where(static argument => argument.Name is not "subject" && MergedNames.Contains(argument.Name) is false));
        return [.. result];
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
