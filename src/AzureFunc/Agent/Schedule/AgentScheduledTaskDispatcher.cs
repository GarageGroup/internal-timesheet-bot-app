using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class AgentScheduledTaskDispatchResult(int Run, int Skipped, int Lost, int Failed);

internal interface IAgentScheduledTaskDispatcher
{
    ValueTask<AgentScheduledTaskDispatchResult> RunDueAsync(CancellationToken cancellationToken);
}

internal sealed class AgentScheduledTaskDispatcher(
    IAgentScheduledTaskStore store, IAgentScheduledTaskRunner runner, TimeProvider timeProvider, ILogger logger)
    : IAgentScheduledTaskDispatcher
{
    public async ValueTask<AgentScheduledTaskDispatchResult> RunDueAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var tasks = await store.GetDueAsync(now, 50, cancellationToken).ConfigureAwait(false);
        var run = 0;
        var skipped = 0;
        var lost = 0;
        var failed = 0;

        foreach (var task in tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var next = AgentScheduleCalculator.GetNextRun(task.Schedule, now);
                if (await store.TryClaimAsync(task, next, cancellationToken).ConfigureAwait(false) is false)
                {
                    lost++;
                    continue;
                }

                if (now - task.NextRunAt > TimeSpan.FromHours(1))
                {
                    skipped++;
                    continue;
                }

                var status = await runner.RunAsync(task, cancellationToken).ConfigureAwait(false);
                if (status is AgentScheduledTaskRunStatus.Sent or AgentScheduledTaskRunStatus.NothingToSend)
                {
                    run++;
                }
                else
                {
                    failed++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Scheduled task dispatch failed");
                failed++;
            }
        }

        return new(run, skipped, lost, failed);
    }
}

internal sealed class DisabledAgentScheduledTaskDispatcher : IAgentScheduledTaskDispatcher
{
    public ValueTask<AgentScheduledTaskDispatchResult> RunDueAsync(CancellationToken cancellationToken)
        =>
        new(new AgentScheduledTaskDispatchResult(0, 0, 0, 0));
}
