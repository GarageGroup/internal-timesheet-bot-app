using System;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduleCalculatorTest
{
    private static readonly AgentSchedule Daily = new(AgentScheduleKind.Daily, new(12, 30), "Europe/Moscow");

    [Theory]
    [InlineData(29, 4)]
    [InlineData(30, 5)]
    [InlineData(31, 5)]
    public static void GetNextRun_Daily_ExpectFirstRunStrictlyAfterInput(int afterMinute, int expectedDay)
        => AssertRun(Utc(2027, 1, expectedDay, 9, 30), Daily, Utc(2027, 1, 4, 9, afterMinute));

    [Fact]
    public static void GetNextRun_Weekly_ExpectSelectedDaysAcrossWeeks()
    {
        var schedule = Daily with
        {
            Kind = AgentScheduleKind.Weekly,
            DaysOfWeek = [DayOfWeek.Wednesday, DayOfWeek.Monday]
        };

        var monday = Utc(2027, 1, 4, 9, 30);
        var wednesday = Utc(2027, 1, 6, 9, 30);
        AssertRun(monday, schedule, monday.AddMinutes(-1));
        AssertRun(wednesday, schedule, monday);
        AssertRun(Utc(2027, 1, 11, 9, 30), schedule, wednesday);
    }

    [Theory]
    [InlineData(2028, 2, 2028, 2, 29)]
    [InlineData(2027, 2, 2027, 2, 28)]
    [InlineData(2027, 4, 2027, 4, 30)]
    [InlineData(2027, 12, 2028, 1, 31)]
    public static void GetNextRun_Monthly_ExpectDayClampedToMonth(
        int year, int month, int expectedYear, int expectedMonth, int expectedDay)
    {
        var schedule = Daily with { Kind = AgentScheduleKind.Monthly, DayOfMonth = 31 };
        var afterDay = month is 12 ? 31 : 1;
        AssertRun(Utc(expectedYear, expectedMonth, expectedDay, 9, 30), schedule, Utc(year, month, afterDay, 9, 30));
    }

    [Fact]
    public static void GetNextRun_Once_ExpectRunOnlyBeforeItsTime()
    {
        var schedule = Daily with { Kind = AgentScheduleKind.Once, Date = new(2027, 1, 4) };
        var run = Utc(2027, 1, 4, 9, 30);
        AssertRun(run, schedule, run.AddTicks(-1));
        AssertRun(null, schedule, run);
        AssertRun(null, schedule, run.AddTicks(1));
    }

    [Fact]
    public static void GetNextRun_EndDate_ExpectLastDateIncluded()
    {
        var schedule = Daily with { EndDate = new(2027, 1, 4) };
        var run = Utc(2027, 1, 4, 9, 30);
        AssertRun(run, schedule, run.AddTicks(-1));
        AssertRun(null, schedule, run);
    }

    [Theory]
    [InlineData(3, 28, 1)]
    [InlineData(10, 31, 0)]
    public static void GetNextRun_BerlinClockChange_ExpectOneRunAtResolvedInstant(int month, int day, int utcHour)
    {
        var schedule = new AgentSchedule(AgentScheduleKind.Once, new(2, 30), "Europe/Berlin")
        {
            Date = new(2027, month, day)
        };
        var run = Utc(2027, month, day, utcHour, 30);
        AssertRun(run, schedule, run.AddTicks(-1));
        AssertRun(null, schedule, run);
    }

    [Fact]
    public static void GetNextRun_InvalidSchedule_ExpectArgumentException()
        => Assert.Throws<ArgumentException>("schedule", () =>
            AgentScheduleCalculator.GetNextRun(Daily with { Time = new(12, 15) }, Utc(2027, 1, 4, 0, 0)));

    private static void AssertRun(DateTimeOffset? expected, AgentSchedule schedule, DateTimeOffset after)
    {
        var actual = AgentScheduleCalculator.GetNextRun(schedule, after);
        Assert.Equal(expected, actual);
        if (actual is { } run)
        {
            Assert.Equal(TimeSpan.Zero, run.Offset);
        }
    }

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute)
        => new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}
