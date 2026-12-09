using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class AgentScheduledRequestDispatchResult(int Run, int Skipped, int Lost, int Failed);

internal interface IAgentScheduledRequestDispatcher
{
    ValueTask<AgentScheduledRequestDispatchResult> RunDueAsync(CancellationToken cancellationToken);
}

internal sealed class AgentScheduledRequestDispatcher(
    IAgentScheduledRequestStore store, IAgentScheduledRequestRunner runner, TimeProvider timeProvider, ILogger logger)
    : IAgentScheduledRequestDispatcher
{
    public async ValueTask<AgentScheduledRequestDispatchResult> RunDueAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var requests = await store.GetDueAsync(now, 50, cancellationToken).ConfigureAwait(false);
        var run = 0;
        var skipped = 0;
        var lost = 0;
        var failed = 0;

        foreach (var request in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var next = AgentScheduleCalculator.GetNextRun(request.Schedule, now);
                if (await store.TryClaimAsync(request, next, cancellationToken).ConfigureAwait(false) is false)
                {
                    lost++;
                    continue;
                }

                if (now - request.NextRunAt > TimeSpan.FromHours(1))
                {
                    skipped++;
                    continue;
                }

                var status = await runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
                if (status is AgentScheduledRequestRunStatus.Sent or AgentScheduledRequestRunStatus.NothingToSend)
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
                logger.LogError(exception, "Scheduled request dispatch failed");
                failed++;
            }
        }

        return new(run, skipped, lost, failed);
    }
}
