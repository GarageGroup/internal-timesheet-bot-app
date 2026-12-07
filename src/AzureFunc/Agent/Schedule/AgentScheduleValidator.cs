using System;
using System.Linq;

namespace GarageGroup.Internal.Timesheet;

internal static class AgentScheduleValidator
{
    public static string? GetError(AgentSchedule schedule)
    {
        if (schedule.Time.Ticks % (TimeSpan.TicksPerMinute * 30) is not 0)
        {
            return "Time must be on the hour or half hour.";
        }

        if (schedule.TimeZoneId is null || TimeZoneInfo.TryFindSystemTimeZoneById(schedule.TimeZoneId, out _) is false)
        {
            return "TimeZoneId must identify a system time zone.";
        }

        return schedule.Kind switch
        {
            AgentScheduleKind.Once when schedule.Date is null => "Date is required for a once schedule.",
            AgentScheduleKind.Once when schedule.EndDate is not null => "EndDate is only allowed for repeating schedules.",
            AgentScheduleKind.Daily or AgentScheduleKind.Weekly or AgentScheduleKind.Monthly when schedule.Date is not null =>
                "Date is only allowed for a once schedule.",
            AgentScheduleKind.Once or AgentScheduleKind.Daily or AgentScheduleKind.Weekly when schedule.DayOfMonth is not null =>
                "DayOfMonth is only allowed for a monthly schedule.",
            AgentScheduleKind.Monthly when schedule.DayOfMonth is not (>= 1 and <= 31) =>
                "DayOfMonth must be between 1 and 31.",
            AgentScheduleKind.Weekly when schedule.DaysOfWeek is null || schedule.DaysOfWeek.Count is 0 ||
                schedule.DaysOfWeek.Any(static day => Enum.IsDefined(day) is false) =>
                "DaysOfWeek must contain valid days for a weekly schedule.",
            AgentScheduleKind.Weekly when schedule.DaysOfWeek.Distinct().Count() != schedule.DaysOfWeek.Count =>
                "DaysOfWeek must not contain duplicates.",
            AgentScheduleKind.Once or AgentScheduleKind.Daily or AgentScheduleKind.Monthly when schedule.DaysOfWeek?.Count is not 0 =>
                "DaysOfWeek must be empty outside a weekly schedule.",
            AgentScheduleKind.Once or AgentScheduleKind.Daily or AgentScheduleKind.Weekly or AgentScheduleKind.Monthly => null,
            _ => "Kind must be a supported schedule kind."
        };
    }
}
