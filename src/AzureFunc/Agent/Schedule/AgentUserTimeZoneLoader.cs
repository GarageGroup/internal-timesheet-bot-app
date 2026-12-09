using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;

namespace GarageGroup.Internal.Timesheet;

// A scheduled request keeps the time zone of the user's Outlook. The bot learns it from a calendar result and remembers it,
// so a user who has never asked the bot about meetings has none yet. Then the bot asks the calendar itself
internal static class AgentUserTimeZoneLoader
{
    internal const string ListMeetingsFunctionName = "list_meetings";

    private static readonly string[] PeriodParameterNames = ["from", "to"];

    // Returns null if the time zone is not known and cannot be requested: the calendar is not connected,
    // its function needs confirmation or the request has failed
    internal static async ValueTask<TimeZoneInfo?> FindAsync(
        Kernel kernel,
        IReadOnlySet<string> noConfirmationFunctions,
        AgentEntityCache entityCache,
        long telegramUserId,
        DateTimeOffset now,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var zoneId = await entityCache.FindUserTimeZoneAsync(telegramUserId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(zoneId))
        {
            var listMeetings = kernel.Plugins
                .SelectMany(static plugin => plugin)
                .FirstOrDefault(function => function.Name is ListMeetingsFunctionName &&
                    AgentToolInvocationFilter.RequiresConfirmation(noConfirmationFunctions, function.PluginName, function.Name) is false);

            if (listMeetings is null)
            {
                return null;
            }

            try
            {
                // Any period gives the time zone. One day is requested, so the answer is small.
                // Only the arguments the function has are passed: an unknown argument may be rejected
                var day = now.UtcDateTime.Date;
                var period = new[] { day, day.AddDays(1) };

                var arguments = new KernelArguments();
                for (var index = 0; index < PeriodParameterNames.Length; index++)
                {
                    var name = PeriodParameterNames[index];
                    if (listMeetings.Metadata.Parameters.Any(parameter => parameter.Name == name))
                    {
                        arguments[name] = period[index].ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
                    }
                }

                var result = await listMeetings.InvokeAsync(kernel, arguments, cancellationToken).ConfigureAwait(false);
                await entityCache.RememberAsync(telegramUserId, result.ToString(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The request is shown with the default time zone, and the user can name another one
                logger.LogWarning(exception, "Failed to get the time zone of the user from the calendar for a scheduled request");
                return null;
            }

            zoneId = entityCache.FindUserTimeZone(telegramUserId);
        }

        return string.IsNullOrEmpty(zoneId) is false && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone) ? zone : null;
    }
}
