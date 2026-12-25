using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

internal interface IAgentScheduledRequestStore
{
    internal static string RequestLimitError(int maxCount)
        =>
        $"The limit is {maxCount} scheduled requests. Delete a request before creating another.";

    ValueTask<IReadOnlyList<AgentScheduledRequest>> GetAsync(long telegramUserId, CancellationToken cancellationToken);

    // Adds a request atomically with respect to the per-user limit.
    ValueTask AddAsync(
        AgentScheduledRequest request, CancellationToken cancellationToken, int maxCount = AgentMessageOption.DefaultMaxScheduledRequestCount);

    ValueTask<bool> DeleteAsync(long telegramUserId, string requestId, CancellationToken cancellationToken);

    // Replaces the text, the schedule and the next run of the request. Returns false if the request has been deleted
    // or changed since it was read: the version of the request must be the stored one
    ValueTask<bool> UpdateAsync(AgentScheduledRequest request, CancellationToken cancellationToken);

    ValueTask<bool> SetPausedAsync(
        long telegramUserId, string requestId, bool isPaused, DateTimeOffset? nextRunAt, CancellationToken cancellationToken);

    // Returns due requests in ascending order of NextRunAt.
    ValueTask<IReadOnlyList<AgentScheduledRequest>> GetDueAsync(DateTimeOffset now, int maxCount, CancellationToken cancellationToken);

    ValueTask<bool> TryClaimAsync(AgentScheduledRequest request, DateTimeOffset? nextRunAt, CancellationToken cancellationToken);
}
