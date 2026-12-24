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

internal sealed class TableAgentScheduledRequestStore(
    TableClient tableClient, ILogger<TableAgentScheduledRequestStore>? logger = null) : IAgentScheduledRequestStore
{
    private const string CreateGuardRowKey = "_create";

    private readonly SemaphoreSlim tableLock = new(1, 1);

    private volatile bool tableCreated;

    public async ValueTask<IReadOnlyList<AgentScheduledRequest>> GetAsync(long telegramUserId, CancellationToken cancellationToken)
    {
        var partition = GetPartitionKey(telegramUserId);
        var filter = TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ne {CreateGuardRowKey}");
        var requests = await ReadAsync(filter, cancellationToken).ConfigureAwait(false);
        return [.. requests.OrderBy(static request => request.CreatedAt).ThenBy(static request => request.Id, StringComparer.Ordinal)];
    }

    public async ValueTask AddAsync(
        AgentScheduledRequest request, CancellationToken cancellationToken, int maxCount = AgentMessageOption.DefaultMaxScheduledRequestCount)
    {
        if (AgentScheduledRequest.IsValidId(request.Id) is false)
        {
            throw new ArgumentException("The request ID must contain 1 to 64 ASCII letters or digits.", nameof(request));
        }

        if (AgentScheduleValidator.GetError(request.Schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(request));
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        var entity = ToEntity(request);
        while (true)
        {
            // Read the guard before counting. A concurrent insert changes its ETag in the same transaction as the new request.
            var existing = await tableClient.GetEntityIfExistsAsync<TableEntity>(
                entity.PartitionKey, CreateGuardRowKey, cancellationToken: cancellationToken).ConfigureAwait(false);

            var requests = await GetAsync(request.TelegramUserId, cancellationToken).ConfigureAwait(false);
            if (requests.Count >= maxCount)
            {
                throw new InvalidOperationException(IAgentScheduledRequestStore.RequestLimitError(maxCount));
            }

            var guard = new TableEntity(entity.PartitionKey, CreateGuardRowKey) { ["LastRequestId"] = request.Id };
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

    public async ValueTask<bool> DeleteAsync(long telegramUserId, string requestId, CancellationToken cancellationToken)
    {
        if (AgentScheduledRequest.IsValidId(requestId) is false)
        {
            return false;
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        return await DeleteAsync(GetPartitionKey(telegramUserId), requestId, ETag.All, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> UpdateAsync(AgentScheduledRequest request, CancellationToken cancellationToken)
    {
        if (AgentScheduledRequest.IsValidId(request.Id) is false || string.IsNullOrWhiteSpace(request.Version) || request.Version == ETag.All.ToString())
        {
            return false;
        }

        if (AgentScheduleValidator.GetError(request.Schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(request));
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Replace removes the properties the new schedule does not have, such as the date of a once request
            _ = await tableClient.UpdateEntityAsync(
                ToEntity(request), new ETag(request.Version), TableUpdateMode.Replace, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }

    public async ValueTask<bool> SetPausedAsync(
        long telegramUserId, string requestId, bool isPaused, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
    {
        if (AgentScheduledRequest.IsValidId(requestId) is false)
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
                    partitionKey, requestId, cancellationToken: cancellationToken).ConfigureAwait(false);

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

    public async ValueTask<IReadOnlyList<AgentScheduledRequest>> GetDueAsync(
        DateTimeOffset now, int maxCount, CancellationToken cancellationToken)
    {
        if (maxCount <= 0)
        {
            return [];
        }

        var filter = TableClient.CreateQueryFilter($"IsPaused eq {false} and NextRunAt le {now.ToUniversalTime()}");
        var requests = await ReadAsync(filter, cancellationToken).ConfigureAwait(false);
        return [.. requests.Where(request => request.IsPaused is false && request.NextRunAt <= now)
            .OrderBy(static request => request.NextRunAt)
            .ThenBy(static request => request.TelegramUserId)
            .ThenBy(static request => request.Id, StringComparer.Ordinal)
            .Take(maxCount)];
    }

    public async ValueTask<bool> TryClaimAsync(
        AgentScheduledRequest request, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
    {
        if (AgentScheduledRequest.IsValidId(request.Id) is false || string.IsNullOrWhiteSpace(request.Version) || request.Version == ETag.All.ToString())
        {
            return false;
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        var partitionKey = GetPartitionKey(request.TelegramUserId);
        var version = new ETag(request.Version);

        if (nextRunAt is null)
        {
            return await DeleteAsync(partitionKey, request.Id, version, cancellationToken).ConfigureAwait(false);
        }

        var entity = new TableEntity(partitionKey, request.Id);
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
        string partitionKey, string requestId, ETag version, CancellationToken cancellationToken)
    {
        try
        {
            var response = await tableClient.DeleteEntityAsync(
                partitionKey, requestId, version, cancellationToken).ConfigureAwait(false);
            return response.Status is not 404;
        }
        catch (RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }

    private async ValueTask<List<AgentScheduledRequest>> ReadAsync(string filter, CancellationToken cancellationToken)
    {
        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        var requests = new List<AgentScheduledRequest>();
        await foreach (var entity in tableClient.QueryAsync<TableEntity>(
            filter: filter, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            try
            {
                requests.Add(FromEntity(entity));
            }
            catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException or InvalidCastException or OverflowException)
            {
                logger?.LogWarning(
                    exception, "Skipping invalid scheduled request row with partition key {PartitionKey} and row key {RowKey}",
                    entity.PartitionKey, entity.RowKey);
            }
        }

        return requests;
    }

    internal static TableEntity ToEntity(AgentScheduledRequest request)
    {
        var schedule = request.Schedule;
        var entity = new TableEntity(GetPartitionKey(request.TelegramUserId), request.Id)
        {
            ["TelegramChatId"] = request.TelegramChatId,
            ["Text"] = request.Text,
            ["CreatedAt"] = request.CreatedAt.ToUniversalTime(),
            ["Locale"] = request.Locale,
            ["IsPaused"] = request.IsPaused,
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

        SetNextRunAt(entity, request.NextRunAt);
        return entity;
    }

    internal static AgentScheduledRequest FromEntity(TableEntity entity)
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

        if (AgentScheduleValidator.GetError(schedule) is not null || AgentScheduledRequest.IsValidId(entity.RowKey) is false ||
            string.IsNullOrWhiteSpace(entity.ETag.ToString()) || entity.ETag == ETag.All)
        {
            throw new FormatException("Invalid scheduled request row.");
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
