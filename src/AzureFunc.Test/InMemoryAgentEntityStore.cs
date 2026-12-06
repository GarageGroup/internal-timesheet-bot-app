using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet.Test;

internal sealed class InMemoryAgentEntityStore : IAgentEntityStore
{
    public Dictionary<(long UserId, string RowKey), AgentEntity> Entities { get; } = [];

    public int SaveCount { get; private set; }

    public List<string> RequestedIds { get; } = [];

    public bool IsFailing { get; set; }

    public ValueTask SaveAsync(
        long telegramUserId, IReadOnlyCollection<KeyValuePair<string, AgentEntity>> entities, CancellationToken cancellationToken)
    {
        ThrowIfFailing();
        SaveCount++;

        foreach (var (id, entity) in entities)
        {
            Entities[(telegramUserId, TableAgentEntityStore.GetRowKey(id))] = entity;
        }

        return default;
    }

    public ValueTask<AgentEntity?> FindAsync(long telegramUserId, string id, CancellationToken cancellationToken)
    {
        ThrowIfFailing();
        RequestedIds.Add(id);

        return new(Entities.GetValueOrDefault((telegramUserId, TableAgentEntityStore.GetRowKey(id))));
    }

    private void ThrowIfFailing()
    {
        if (IsFailing)
        {
            throw new InvalidOperationException("The store is not available.");
        }
    }
}
