using System;
using System.Linq;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class AgentScheduledRequest(
    string Id, long TelegramUserId, long TelegramChatId, string Text, AgentSchedule Schedule, DateTimeOffset CreatedAt)
{
    public string Locale { get; init; } = "ru";

    public DateTimeOffset? NextRunAt { get; init; }

    public bool IsPaused { get; init; }

    public string? Version { get; init; }

    // Every new request must get its identifier from CreateId.
    public static string CreateId()
        =>
        Guid.NewGuid().ToString("N");

    public static bool IsValidId(string? id)
        =>
        id is { Length: > 0 and <= 64 } && id.All(char.IsAsciiLetterOrDigit);
}
