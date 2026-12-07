using System;
using System.Collections.Generic;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class AgentSchedule(AgentScheduleKind Kind, TimeOnly Time, string TimeZoneId)
{
    public DateOnly? Date { get; init; }

    public IReadOnlyList<DayOfWeek> DaysOfWeek { get; init; } = [];

    public int? DayOfMonth { get; init; }

    public DateOnly? EndDate { get; init; }
}
