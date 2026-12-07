using System;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class AgentScheduledTask(
    string Id, long TelegramUserId, long TelegramChatId, string Text, AgentSchedule Schedule, DateTimeOffset CreatedAt)
{
    public string Locale { get; init; } = "ru";

    public DateTimeOffset? NextRunAt { get; init; }

    public bool IsPaused { get; init; }

    public string? Version { get; init; }
}
