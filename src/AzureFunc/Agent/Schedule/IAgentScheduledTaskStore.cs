using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

internal interface IAgentScheduledTaskStore
{
    internal const int MaxTaskCount = 10;

    internal const string TaskLimitError =
        "The user already has 10 scheduled tasks. Delete one before creating another.";

    ValueTask<IReadOnlyList<AgentScheduledTask>> GetAsync(long telegramUserId, CancellationToken cancellationToken);

    // Adds a task atomically with respect to the per-user limit.
    ValueTask AddAsync(AgentScheduledTask task, CancellationToken cancellationToken);

    ValueTask<bool> DeleteAsync(long telegramUserId, string taskId, CancellationToken cancellationToken);

    // Replaces the text, the schedule and the next run of the task. Returns false if the task has been deleted
    // or changed since it was read: the version of the task must be the stored one
    ValueTask<bool> UpdateAsync(AgentScheduledTask task, CancellationToken cancellationToken);

    ValueTask<bool> SetPausedAsync(
        long telegramUserId, string taskId, bool isPaused, DateTimeOffset? nextRunAt, CancellationToken cancellationToken);

    // Returns due tasks in ascending order of NextRunAt.
    ValueTask<IReadOnlyList<AgentScheduledTask>> GetDueAsync(DateTimeOffset now, int maxCount, CancellationToken cancellationToken);

    ValueTask<bool> TryClaimAsync(AgentScheduledTask task, DateTimeOffset? nextRunAt, CancellationToken cancellationToken);
}
