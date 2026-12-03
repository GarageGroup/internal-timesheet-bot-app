using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Data.Tables;

namespace GarageGroup.Internal.Timesheet;

// The rules of a user are the rows of one partition, so a user never gets the rules of another one
internal sealed class TableAgentUserRuleStore(TableClient tableClient) : IAgentUserRuleStore
{
    private const int MaxBatchSize = 100;

    private const string TextProperty = "Text";

    private const string CreatedAtProperty = "CreatedAt";

    private readonly SemaphoreSlim tableLock = new(1, 1);

    private volatile bool tableCreated;

    public async ValueTask<IReadOnlyList<AgentUserRule>> GetAsync(long telegramUserId, CancellationToken cancellationToken)
    {
        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        var rules = new List<AgentUserRule>();
        var query = tableClient.QueryAsync<TableEntity>(
            filter: TableClient.CreateQueryFilter($"PartitionKey eq {GetPartitionKey(telegramUserId)}"),
            cancellationToken: cancellationToken);

        await foreach (var entity in query.ConfigureAwait(false))
        {
            rules.Add(new(entity.RowKey, entity.GetString(TextProperty).OrEmpty(), entity.GetDateTimeOffset(CreatedAtProperty) ?? default));
        }

        // The identifier breaks the tie, so the numbers of the rules shown to the user do not change between requests
        return [.. rules.OrderBy(static rule => rule.CreatedAt).ThenBy(static rule => rule.Id, StringComparer.Ordinal)];
    }

    public async ValueTask AddAsync(long telegramUserId, AgentUserRule rule, CancellationToken cancellationToken)
    {
        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        var entity = new TableEntity(GetPartitionKey(telegramUserId), rule.Id)
        {
            [TextProperty] = rule.Text,
            [CreatedAtProperty] = rule.CreatedAt
        };

        _ = await tableClient.UpsertEntityAsync(entity, TableUpdateMode.Replace, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> DeleteAsync(long telegramUserId, string ruleId, CancellationToken cancellationToken)
    {
        if (IsValidRowKey(ruleId) is false)
        {
            return false;
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // The client reports a missing row with the status of the response instead of an exception
            var response = await tableClient.DeleteEntityAsync(
                GetPartitionKey(telegramUserId), ruleId, ETag.All, cancellationToken).ConfigureAwait(false);

            return response.Status is not 404;
        }
        catch (RequestFailedException exception) when (exception.Status is 404)
        {
            return false;
        }
    }

    public async ValueTask<int> ClearAsync(long telegramUserId, CancellationToken cancellationToken)
    {
        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        var actions = new List<TableTransactionAction>();
        var query = tableClient.QueryAsync<TableEntity>(
            filter: TableClient.CreateQueryFilter($"PartitionKey eq {GetPartitionKey(telegramUserId)}"),
            select: ["PartitionKey", "RowKey"],
            cancellationToken: cancellationToken);

        await foreach (var entity in query.ConfigureAwait(false))
        {
            actions.Add(new(TableTransactionActionType.Delete, entity, ETag.All));
        }

        foreach (var batch in actions.Chunk(MaxBatchSize))
        {
            _ = await tableClient.SubmitTransactionAsync(batch, cancellationToken).ConfigureAwait(false);
        }

        return actions.Count;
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

    // The identifier comes from the model, so it must not contain characters that are forbidden in a table row key
    private static bool IsValidRowKey(string value)
    {
        if (value.Length is 0 or > 64)
        {
            return false;
        }

        foreach (var symbol in value)
        {
            if (char.IsAsciiLetterOrDigit(symbol) is false)
            {
                return false;
            }
        }

        return true;
    }

    private static string GetPartitionKey(long telegramUserId)
        =>
        telegramUserId.ToString(CultureInfo.InvariantCulture);
}
