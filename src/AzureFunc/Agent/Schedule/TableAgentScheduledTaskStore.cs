using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal sealed class TableAgentScheduledTaskStore(
    TableClient tableClient, ILogger<TableAgentScheduledTaskStore>? logger = null) : IAgentScheduledTaskStore
{
    private const string CreateGuardRowKey = "_create";

    private readonly SemaphoreSlim tableLock = new(1, 1);

    private volatile bool tableCreated;

    public async ValueTask<IReadOnlyList<AgentScheduledTask>> GetAsync(long telegramUserId, CancellationToken cancellationToken)
    {
        var partition = GetPartitionKey(telegramUserId);
        var filter = TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ne {CreateGuardRowKey}");
        var tasks = await ReadAsync(filter, cancellationToken).ConfigureAwait(false);
        return [.. tasks.OrderBy(static task => task.CreatedAt).ThenBy(static task => task.Id, StringComparer.Ordinal)];
    }

    public async ValueTask AddAsync(AgentScheduledTask task, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(task.Id) is false)
        {
            throw new ArgumentException("The task ID must contain 1 to 64 ASCII letters or digits.", nameof(task));
        }

        if (AgentScheduleValidator.GetError(task.Schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(task));
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        var entity = ToEntity(task);
        while (true)
        {
            // Read the guard before counting. A concurrent insert changes its ETag in the same transaction as the new task.
            var existing = await tableClient.GetEntityIfExistsAsync<TableEntity>(
                entity.PartitionKey, CreateGuardRowKey, cancellationToken: cancellationToken).ConfigureAwait(false);

            var tasks = await GetAsync(task.TelegramUserId, cancellationToken).ConfigureAwait(false);
            if (tasks.Count >= IAgentScheduledTaskStore.MaxTaskCount)
            {
                throw new InvalidOperationException(IAgentScheduledTaskStore.TaskLimitError);
            }

            var guard = new TableEntity(entity.PartitionKey, CreateGuardRowKey) { ["LastTaskId"] = task.Id };
            var guardAction = existing.HasValue && existing.Value is { } previousGuard
                ? new TableTransactionAction(TableTransactionActionType.UpdateReplace, guard, previousGuard.ETag)
                : new TableTransactionAction(TableTransactionActionType.Add, guard);
            try
            {
                _ = await tableClient.SubmitTransactionAsync(
                    [guardAction, new(TableTransactionActionType.Add, entity)], cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (TableTransactionFailedException exception) when (
                exception.FailedTransactionActionIndex is 0 && exception.Status is 409 or 412)
            {
                // Another create won. Recount against the new guard before retrying.
            }
        }
    }

    public async ValueTask<bool> DeleteAsync(long telegramUserId, string taskId, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(taskId) is false)
        {
            return false;
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        return await DeleteAsync(GetPartitionKey(telegramUserId), taskId, ETag.All, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> UpdateAsync(AgentScheduledTask task, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(task.Id) is false || string.IsNullOrWhiteSpace(task.Version) || task.Version == ETag.All.ToString())
        {
            return false;
        }

        if (AgentScheduleValidator.GetError(task.Schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(task));
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Replace removes the properties the new schedule does not have, such as the date of a once task
            _ = await tableClient.UpdateEntityAsync(
                ToEntity(task), new ETag(task.Version), TableUpdateMode.Replace, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }

    public async ValueTask<bool> SetPausedAsync(
        long telegramUserId, string taskId, bool isPaused, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(taskId) is false)
        {
            return false;
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        var partitionKey = GetPartitionKey(telegramUserId);

        while (true)
        {
            try
            {
                var response = await tableClient.GetEntityAsync<TableEntity>(
                    partitionKey, taskId, cancellationToken: cancellationToken).ConfigureAwait(false);

                var entity = response.Value;
                entity["IsPaused"] = isPaused;
                SetNextRunAt(entity, nextRunAt);

                // Replace removes NextRunAt when it is cleared.
                _ = await tableClient.UpdateEntityAsync(
                    entity, entity.ETag, TableUpdateMode.Replace, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (RequestFailedException exception) when (exception.Status is 404)
            {
                return false;
            }
            catch (RequestFailedException exception) when (exception.Status is 412)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    public async ValueTask<IReadOnlyList<AgentScheduledTask>> GetDueAsync(
        DateTimeOffset now, int maxCount, CancellationToken cancellationToken)
    {
        if (maxCount <= 0)
        {
            return [];
        }

        var filter = TableClient.CreateQueryFilter($"IsPaused eq {false} and NextRunAt le {now.ToUniversalTime()}");
        var tasks = await ReadAsync(filter, cancellationToken).ConfigureAwait(false);
        return [.. tasks.Where(task => task.IsPaused is false && task.NextRunAt <= now)
            .OrderBy(static task => task.NextRunAt)
            .ThenBy(static task => task.TelegramUserId)
            .ThenBy(static task => task.Id, StringComparer.Ordinal)
            .Take(maxCount)];
    }

    public async ValueTask<bool> TryClaimAsync(
        AgentScheduledTask task, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(task.Id) is false || string.IsNullOrWhiteSpace(task.Version) || task.Version == ETag.All.ToString())
        {
            return false;
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        var partitionKey = GetPartitionKey(task.TelegramUserId);
        var version = new ETag(task.Version);

        if (nextRunAt is null)
        {
            return await DeleteAsync(partitionKey, task.Id, version, cancellationToken).ConfigureAwait(false);
        }

        var entity = new TableEntity(partitionKey, task.Id);
        SetNextRunAt(entity, nextRunAt);
        try
        {
            _ = await tableClient.UpdateEntityAsync(
                entity, version, TableUpdateMode.Merge, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }

    private async ValueTask<bool> DeleteAsync(
        string partitionKey, string taskId, ETag version, CancellationToken cancellationToken)
    {
        try
        {
            var response = await tableClient.DeleteEntityAsync(
                partitionKey, taskId, version, cancellationToken).ConfigureAwait(false);
            return response.Status is not 404;
        }
        catch (RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }

    private async ValueTask<List<AgentScheduledTask>> ReadAsync(string filter, CancellationToken cancellationToken)
    {
        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        var tasks = new List<AgentScheduledTask>();
        await foreach (var entity in tableClient.QueryAsync<TableEntity>(
            filter: filter, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            try
            {
                tasks.Add(FromEntity(entity));
            }
            catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException or InvalidCastException or OverflowException)
            {
                logger?.LogWarning(
                    exception, "Skipping invalid scheduled task row with partition key {PartitionKey} and row key {RowKey}",
                    entity.PartitionKey, entity.RowKey);
            }
        }

        return tasks;
    }

    internal static TableEntity ToEntity(AgentScheduledTask task)
    {
        var schedule = task.Schedule;
        var entity = new TableEntity(GetPartitionKey(task.TelegramUserId), task.Id)
        {
            ["TelegramChatId"] = task.TelegramChatId,
            ["Text"] = task.Text,
            ["CreatedAt"] = task.CreatedAt.ToUniversalTime(),
            ["Locale"] = task.Locale,
            ["IsPaused"] = task.IsPaused,
            ["Kind"] = schedule.Kind.ToString(),
            ["Time"] = schedule.Time.ToString("HH:mm", CultureInfo.InvariantCulture),
            ["TimeZoneId"] = schedule.TimeZoneId,
            ["DaysOfWeek"] = string.Join(",", schedule.DaysOfWeek)
        };

        if (schedule.Date is DateOnly date)
        {
            entity["Date"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (schedule.EndDate is DateOnly endDate)
        {
            entity["EndDate"] = endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (schedule.DayOfMonth is int dayOfMonth)
        {
            entity["DayOfMonth"] = dayOfMonth;
        }

        SetNextRunAt(entity, task.NextRunAt);
        return entity;
    }

    internal static AgentScheduledTask FromEntity(TableEntity entity)
    {
        var days = GetRequiredString(entity, "DaysOfWeek");
        var schedule = new AgentSchedule(
            Enum.Parse<AgentScheduleKind>(GetRequiredString(entity, "Kind")),
            TimeOnly.ParseExact(GetRequiredString(entity, "Time"), "HH:mm", CultureInfo.InvariantCulture),
            GetRequiredString(entity, "TimeZoneId"))
        {
            Date = ReadDate(entity, "Date"),
            EndDate = ReadDate(entity, "EndDate"),
            DayOfMonth = entity.GetInt32("DayOfMonth"),
            DaysOfWeek = days.Length is 0 ? [] : Array.ConvertAll(days.Split(','), Enum.Parse<DayOfWeek>)
        };

        if (AgentScheduleValidator.GetError(schedule) is not null || AgentScheduledTask.IsValidId(entity.RowKey) is false ||
            string.IsNullOrWhiteSpace(entity.ETag.ToString()) || entity.ETag == ETag.All)
        {
            throw new FormatException("Invalid scheduled task row.");
        }

        return new(
            entity.RowKey,
            long.Parse(entity.PartitionKey, CultureInfo.InvariantCulture),
            entity.GetInt64("TelegramChatId") ?? throw new FormatException("Missing TelegramChatId."),
            GetRequiredString(entity, "Text"),
            schedule,
            entity.GetDateTimeOffset("CreatedAt") ?? throw new FormatException("Missing CreatedAt."))
        {
            Locale = GetRequiredString(entity, "Locale"),
            IsPaused = entity.GetBoolean("IsPaused") ?? throw new FormatException("Missing IsPaused."),
            NextRunAt = entity.GetDateTimeOffset("NextRunAt")?.ToUniversalTime(),
            Version = entity.ETag.ToString()
        };
    }

    private static string GetRequiredString(TableEntity entity, string propertyName)
        =>
        entity.GetString(propertyName) ?? throw new FormatException($"Missing {propertyName}.");

    private static DateOnly? ReadDate(TableEntity entity, string propertyName)
        =>
        entity.GetString(propertyName) is string date
            ? DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;

    private static void SetNextRunAt(TableEntity entity, DateTimeOffset? nextRunAt)
    {
        if (nextRunAt is DateTimeOffset value)
        {
            entity["NextRunAt"] = value.ToUniversalTime();
        }
        else
        {
            _ = entity.Remove("NextRunAt");
        }
    }

    private async ValueTask EnsureTableAsync(CancellationToken cancellationToken)
    {
        if (tableCreated)
        {
            return;
        }

        await tableLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (tableCreated is false)
            {
                _ = await tableClient.CreateIfNotExistsAsync(cancellationToken).ConfigureAwait(false);
                tableCreated = true;
            }
        }
        finally
        {
            _ = tableLock.Release();
        }
    }

    private static string GetPartitionKey(long telegramUserId)
        =>
        telegramUserId.ToString(CultureInfo.InvariantCulture);
}
