using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;

namespace GarageGroup.Internal.Timesheet;

partial class AgentEmployeeSummaryPlugin
{
    private async Task<List<Employee>> GetEmployeesAsync(Kernel kernel, CancellationToken cancellationToken)
    {
        var users = new List<Employee>();
        var ids = new HashSet<Guid>();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await ReadAsync<UserPage>(
                kernel, timesheet[Search], new() { ["skip"] = users.Count, ["top"] = PageSize }, cancellationToken).ConfigureAwait(false);
            if (page.Users is null)
            {
                throw Incomplete(Search);
            }

            foreach (var user in page.Users)
            {
                if (user.UserId == Guid.Empty || ids.Add(user.UserId) is false)
                {
                    throw Incomplete(Search);
                }

                users.Add(user);
            }

            if (page.NextSkip is null)
            {
                return users;
            }

            if (page.Users.Length is 0 || page.NextSkip.Equals(users.Count) is false)
            {
                throw Incomplete(Search);
            }
        }
    }

    private async Task<Dictionary<Guid, Entry[]>> GetEntriesAsync(
        Kernel kernel, Employee[] selected, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var entries = new Dictionary<Guid, Entry[]>();
        foreach (var batch in selected.Chunk(PageSize))
        {
            var args = new KernelArguments
            {
                ["dateFrom"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["dateTo"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["userIds"] = JsonSerializer.SerializeToElement(batch.Select(static user => user.UserId))
            };
            var page = await ReadAsync<EntryPage>(kernel, timesheet[Entries], args, cancellationToken).ConfigureAwait(false);
            var expected = batch.Select(static user => user.UserId).ToHashSet();
            if (page.Users is null || expected.SetEquals(page.Users.Select(static user => user.UserId)) is false)
            {
                throw Incomplete(Entries);
            }

            foreach (var group in page.Users)
            {
                if (group.Timesheets is null ||
                    group.Timesheets.Any(item => item.Date < from || item.Date > to || item.Duration is null || item.IsActive is null) ||
                    entries.TryAdd(group.UserId, group.Timesheets) is false)
                {
                    throw Incomplete(Entries);
                }
            }
        }

        return entries;
    }

    private static async Task<T> ReadAsync<T>(
        Kernel kernel, KernelFunction function, KernelArguments arguments, CancellationToken cancellationToken) where T : class
    {
        var result = await function.InvokeAsync(kernel, arguments, cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(result.ToString());
            var root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object ||
                (root.TryGetProperty("isSuccess", out var success) && success.ValueKind is not JsonValueKind.True))
            {
                throw Incomplete(function.Name);
            }

            return root.Deserialize<T>(JsonSerializerOptions.Web) ?? throw Incomplete(function.Name);
        }
        catch (JsonException)
        {
            throw Incomplete(function.Name);
        }
    }

    private static InvalidOperationException Incomplete(string operation)
        =>
        new($"Incomplete data from {operation}. Do not report missing time or treat an error as an empty result.");

    private sealed record UserPage(Employee[]? Users, int? NextSkip);

    private sealed record Employee(Guid UserId, string? FullName, string? Email, string? TimesheetType);

    private sealed record CalendarPage(Day[]? Days);

    private sealed record Day(DateOnly Date, bool? IsWorkingDay);

    private sealed record EntryPage(Group[]? Users);

    private sealed record Group(Guid UserId, Entry[]? Timesheets);

    private sealed record Entry(DateOnly Date, decimal? Duration, bool? IsActive);

    private sealed record LeavePage(Request[]? Requests);

    private sealed record Request(
        Guid UserId, DateOnly StartDate, DateOnly EndDate, string? Type, string? Status, bool? IsActive, string? DurationType, decimal? DurationDays);
}
