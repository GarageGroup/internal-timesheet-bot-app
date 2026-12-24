using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;

namespace GarageGroup.Internal.Timesheet;

internal sealed partial class AgentEmployeeSummaryPlugin(KernelPlugin timesheet, KernelPlugin calendar)
{
    internal const string PluginName = "EmployeeReports";

    internal const string FunctionName = "get-employees-timesheet-summary";

    private const string Search = "search-users";

    private const string Entries = "get-timesheets-by-users";

    private const string Leave = "get-pto-requests";

    private const string Calendar = "get-production-calendar-days";

    private const int PageSize = 50;

    internal static bool IsManagerOperation(string? name)
        =>
        name is Search or Entries or Leave;

    // Use only the OpenAPI operations available for this user's token and permitted without confirmation.
    internal static KernelPlugin? TryCreate(IEnumerable<KernelPlugin> plugins, AgentToolOption[] tools)
    {
        KernelPlugin? Find(string name, params string[] operations)
        {
            var tool = tools.FirstOrDefault(item => item.Type is AgentToolType.OpenApi && item.Name == name);
            var plugin = plugins.FirstOrDefault(item => item.Name == name);
            if (tool is null || plugin is null)
            {
                return null;
            }

            return operations.All(operation => plugin.Any(function => function.Name == operation) &&
                (tool.NoConfirmationOperations.Contains(operation, StringComparer.OrdinalIgnoreCase) ||
                 tool.NoConfirmationOperations.Contains(AgentToolInvocationFilter.AnyFunction))) ? plugin : null;
        }

        var api = Find("Timesheet", Search, Entries, Leave);
        var days = Find(AgentToolOption.ProductionCalendarName, Calendar);
        if (api is null || days is null ||
            api[Entries].Metadata.Parameters.Any(static parameter => parameter.Name == "userIds") is false ||
            api[Leave].Metadata.Parameters.Any(static parameter => parameter.Name == "userId"))
        {
            return null;
        }

        return KernelPluginFactory.CreateFromObject(new AgentEmployeeSummaryPlugin(api, days), PluginName);
    }

    [KernelFunction(FunctionName)]
    [Description("Collect all active employees, daily hours, leave requests and the Russian work calendar for a team report. " +
        "Use once per period instead of per-user calls. Does not decide which days are missing.")]
    public async Task<string> GetAsync(
        Kernel kernel,
        [Description("First inclusive date yyyy-MM-dd")] string dateFrom,
        [Description("Last inclusive date yyyy-MM-dd")] string dateTo,
        CancellationToken cancellationToken,
        [Description("Optional filter: Hourly or Proportional. Omit for all employees.")] string? timesheetType = null)
    {
        if (DateOnly.TryParseExact(dateFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) is false ||
            DateOnly.TryParseExact(dateTo, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to) is false ||
            to < from || to.DayNumber - from.DayNumber >= 366 || timesheetType is not (null or "Hourly" or "Proportional"))
        {
            throw new InvalidOperationException("Use an inclusive period of 1 to 366 days and a valid timesheet type.");
        }

        KernelArguments Period() => new() { ["dateFrom"] = dateFrom, ["dateTo"] = dateTo };

        var users = await GetEmployeesAsync(kernel, cancellationToken).ConfigureAwait(false);
        var selected = users.Where(user => timesheetType is null || user.TimesheetType == timesheetType).ToArray();
        var dates = Period();
        dates["country"] = "RU";
        var days = await ReadAsync<CalendarPage>(kernel, calendar[Calendar], dates, cancellationToken).ConfigureAwait(false);
        var expectedDates = Enumerable.Range(from.DayNumber, to.DayNumber - from.DayNumber + 1).ToHashSet();
        if (days.Days is null || days.Days.Any(day => day.IsWorkingDay is null || expectedDates.Remove(day.Date.DayNumber) is false) ||
            expectedDates.Count > 0)
        {
            throw Incomplete(Calendar);
        }

        var leave = await ReadAsync<LeavePage>(kernel, timesheet[Leave], Period(), cancellationToken).ConfigureAwait(false);
        if (leave.Requests is null || leave.Requests.Any(static item => item.UserId == Guid.Empty || item.StartDate == default ||
            item.EndDate < item.StartDate || item.IsActive is null || item.Type is null || item.Status is null))
        {
            throw Incomplete(Leave);
        }

        var requests = leave.Requests.ToLookup(static item => item.UserId);
        var entries = await GetEntriesAsync(kernel, selected, from, to, cancellationToken).ConfigureAwait(false);

        return JsonSerializer.Serialize(new
        {
            from,
            to,
            country = "RU",
            workingDates = days.Days.Where(static day => day.IsWorkingDay is true).Select(static day => day.Date).Order(),
            activeCount = users.Count,
            hourlyCount = users.Count(static user => user.TimesheetType is "Hourly"),
            proportionalCount = users.Count(static user => user.TimesheetType is "Proportional"),
            checkedCount = entries.Count,
            withoutType = users.Where(static user => user.TimesheetType is null).Select(static user => new { user.FullName, user.Email }),
            employees = selected.Select(user => new
            {
                user.FullName,
                user.Email,
                user.TimesheetType,
                timesheets = entries[user.UserId].Where(static item => item.IsActive is true)
                    .GroupBy(static item => item.Date).OrderBy(static group => group.Key)
                    .Select(static group => new
                    {
                        date = group.Key,
                        hours = group.Sum(static item => item.Duration),
                        hasPositiveEntry = group.Any(static item => item.Duration > 0)
                    }),
                absences = requests[user.UserId].Select(static item => new
                {
                    item.StartDate, item.EndDate, item.Type, item.Status, item.IsActive, item.DurationType, item.DurationDays
                })
            })
        }, JsonSerializerOptions.Web);
    }
}
