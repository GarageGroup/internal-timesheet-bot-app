using System.Threading.Tasks;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

public static class AgentScheduleTimerFunction
{
    // A request runs on a half-hour, so the timer fires at the same minutes. The switch is not checked here:
    // when the scheduled requests are off, the registered dispatcher does nothing
    [Function("AgentScheduleTimer")]
    public static async Task RunAsync([TimerTrigger("0 0,30 * * * *")] TimerInfo timer, FunctionContext context)
    {
        var serviceProvider = context.InstanceServices;
        var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AgentScheduleTimer");

        if (timer.IsPastDue)
        {
            // A late call still handles the due requests: a run that is more than one hour late is skipped by the dispatcher
            logger.LogWarning("The timer of the scheduled requests has fired late");
        }

        var result = await serviceProvider.GetRequiredService<IAgentScheduledRequestDispatcher>()
            .RunDueAsync(context.CancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "The scheduled requests have been handled: {Run} run, {Skipped} skipped, {Lost} lost, {Failed} failed",
            result.Run, result.Skipped, result.Lost, result.Failed);
    }
}
