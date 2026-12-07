using System;
using System.Linq;

namespace GarageGroup.Internal.Timesheet;

internal static class AgentScheduleCalculator
{
    public static DateTimeOffset? GetNextRun(AgentSchedule schedule, DateTimeOffset after)
    {
        if (AgentScheduleValidator.GetError(schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(schedule));
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId);
        if (schedule.Date is { } onceDate)
        {
            var run = GetRun(onceDate, schedule.Time, zone);
            return run > after ? run : null;
        }

        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, zone).DateTime);
        // A run shifted through a gap can land on the following local date.
        var firstDay = Math.Max(0, localDate.DayNumber - 1);
        var lastDay = (schedule.EndDate ?? DateOnly.MaxValue).DayNumber;
        for (var day = firstDay; day <= lastDay; day++)
        {
            var date = DateOnly.FromDayNumber(day);
            if (MatchesDate(schedule, date) && GetRun(date, schedule.Time, zone) is { } run && run > after)
            {
                return run;
            }
        }

        return null;
    }

    private static bool MatchesDate(AgentSchedule schedule, DateOnly date)
        => schedule.Kind switch
        {
            AgentScheduleKind.Daily => true,
            AgentScheduleKind.Weekly => schedule.DaysOfWeek.Contains(date.DayOfWeek),
            AgentScheduleKind.Monthly => date.Day == Math.Min(
                schedule.DayOfMonth!.Value, DateTime.DaysInMonth(date.Year, date.Month)),
            _ => false
        };

    private static DateTimeOffset? GetRun(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(time);
        if (zone.IsInvalidTime(local))
        {
            var before = local;
            var after = local;
            do
            {
                before = before.AddMinutes(-1);
            }
            while (zone.IsInvalidTime(before));

            do
            {
                after = after.AddMinutes(1);
            }
            while (zone.IsInvalidTime(after));

            local += zone.GetUtcOffset(after) - zone.GetUtcOffset(before);
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        var utcTicks = local.Ticks - offset.Ticks;
        return utcTicks >= DateTime.MinValue.Ticks && utcTicks <= DateTime.MaxValue.Ticks
            ? new DateTimeOffset(utcTicks, TimeSpan.Zero)
            : null;
    }
}
