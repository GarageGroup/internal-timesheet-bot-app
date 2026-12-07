using System;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduleValidatorTest
{
    [Fact]
    public static void GetError_ValidSchedules_ExpectNull()
    {
        Assert.Null(AgentScheduleValidator.GetError(Once));
        Assert.Null(AgentScheduleValidator.GetError(Daily));
        Assert.Null(AgentScheduleValidator.GetError(Weekly));
        Assert.Null(AgentScheduleValidator.GetError(Monthly));
    }

    [Fact]
    public static void GetError_InvalidSchedules_ExpectFieldName()
    {
        (AgentSchedule Schedule, string Field)[] cases =
        [
            (Daily with { Time = new(12, 15) }, "Time"),
            (Daily with { Time = new(12, 30, 1) }, "Time"),
            (Daily with { Time = new TimeOnly(12, 30).Add(TimeSpan.FromTicks(1)) }, "Time"),
            (Daily with { TimeZoneId = "Invalid/Zone" }, "TimeZoneId"),
            (Once with { Date = null }, "Date"),
            (Once with { DaysOfWeek = [DayOfWeek.Monday] }, "DaysOfWeek"),
            (Once with { DayOfMonth = 1 }, "DayOfMonth"),
            (Once with { EndDate = RunDate }, "EndDate"),
            (Daily with { Date = RunDate }, "Date"),
            (Daily with { DaysOfWeek = [DayOfWeek.Monday] }, "DaysOfWeek"),
            (Daily with { DayOfMonth = 1 }, "DayOfMonth"),
            (Weekly with { DaysOfWeek = [] }, "DaysOfWeek"),
            (Weekly with { DaysOfWeek = [DayOfWeek.Monday, DayOfWeek.Monday] }, "DaysOfWeek"),
            (Weekly with { DaysOfWeek = [DayOfWeek.Monday, (DayOfWeek)7] }, "DaysOfWeek"),
            (Weekly with { Date = RunDate }, "Date"),
            (Weekly with { DayOfMonth = 1 }, "DayOfMonth"),
            (Monthly with { Date = RunDate }, "Date"),
            (Monthly with { DaysOfWeek = [DayOfWeek.Monday] }, "DaysOfWeek"),
            (Monthly with { DayOfMonth = null }, "DayOfMonth"),
            (Monthly with { DayOfMonth = 0 }, "DayOfMonth"),
            (Monthly with { DayOfMonth = 32 }, "DayOfMonth"),
            (Daily with { Kind = (AgentScheduleKind)4 }, "Kind")
        ];

        foreach (var (schedule, field) in cases)
        {
            Assert.StartsWith(field + " ", AgentScheduleValidator.GetError(schedule));
        }
    }

    private static readonly DateOnly RunDate = new(2027, 1, 1);

    private static readonly AgentSchedule Once = new(AgentScheduleKind.Once, new(12, 30), "Europe/Moscow")
    {
        Date = RunDate
    };

    private static readonly AgentSchedule Daily = new(AgentScheduleKind.Daily, new(12, 0), "Europe/Moscow");

    private static readonly AgentSchedule Weekly = Daily with
    {
        Kind = AgentScheduleKind.Weekly,
        DaysOfWeek = [DayOfWeek.Monday, DayOfWeek.Wednesday],
        EndDate = RunDate
    };

    private static readonly AgentSchedule Monthly = Daily with { Kind = AgentScheduleKind.Monthly, DayOfMonth = 31 };
}
