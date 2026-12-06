using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Data.Tables;

namespace GarageGroup.Internal.Timesheet;

// The objects of a user are the rows of one partition, so a user never gets a name of an object of another one
internal sealed class TableAgentEntityStore(TableClient tableClient) : IAgentEntityStore
{
    private const int MaxBatchSize = 100;

    // A table property holds up to 32K characters. A longer text is not a name, and one such row would fail the whole batch
    private const int MaxDisplayLength = 2000;

    private const int MaxDetailsJsonLength = 30000;

    // Texts in Cyrillic are kept as they are: an escaped one is six times longer
    private static readonly JsonSerializerOptions DetailsJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const string DisplayProperty = "Display";

    private const string DetailsJsonProperty = "DetailsJson";

    private const string FinProjectProperty = "FinProject";

    private readonly SemaphoreSlim tableLock = new(1, 1);

    private volatile bool tableCreated;

    public async ValueTask SaveAsync(
        long telegramUserId, IReadOnlyCollection<KeyValuePair<string, AgentEntity>> entities, CancellationToken cancellationToken)
    {
        var partitionKey = GetPartitionKey(telegramUserId);

        // A batch must not have two operations for one row: the latest value of an object wins
        var rows = new Dictionary<string, TableEntity>(StringComparer.Ordinal);

        foreach (var (id, entity) in entities)
        {
            var detailsJson = entity.Details is null ? null : JsonSerializer.Serialize(entity.Details, DetailsJsonOptions);
            if (entity.Display.Length > MaxDisplayLength || detailsJson?.Length > MaxDetailsJsonLength)
            {
                continue;
            }

            var rowKey = GetRowKey(id);
            rows[rowKey] = new(partitionKey, rowKey)
            {
                [DisplayProperty] = entity.Display,
                [DetailsJsonProperty] = detailsJson,
                [FinProjectProperty] = entity.FinProject
            };
        }

        if (rows.Count is 0)
        {
            return;
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        foreach (var batch in rows.Values.Chunk(MaxBatchSize))
        {
            _ = await tableClient.SubmitTransactionAsync(
                batch.Select(static row => new TableTransactionAction(TableTransactionActionType.UpsertReplace, row)),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask<AgentEntity?> FindAsync(long telegramUserId, string id, CancellationToken cancellationToken)
    {
        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        var response = await tableClient.GetEntityIfExistsAsync<TableEntity>(
            GetPartitionKey(telegramUserId), GetRowKey(id), cancellationToken: cancellationToken).ConfigureAwait(false);

        if (response.HasValue is false || response.Value is not TableEntity row ||
            row.GetString(DisplayProperty).OrNullIfEmpty() is not string display)
        {
            return null;
        }

        var details = row.GetString(DetailsJsonProperty).OrNullIfEmpty() is string detailsJson
            ? JsonSerializer.Deserialize<AgentActionArgument[]>(detailsJson)
            : null;

        return new(display, details)
        {
            FinProject = row.GetString(FinProjectProperty).OrNullIfEmpty()
        };
    }

    // A GUID is a valid row key as it is. Any other identifier, such as an email address or an identifier of a meeting,
    // may have characters that are forbidden in a row key, so its hash is used. The letter case is ignored like in the cache
    internal static string GetRowKey(string id)
        =>
        Guid.TryParse(id, out var guid)
            ? guid.ToString("D")
            : "h" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToLowerInvariant())));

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
