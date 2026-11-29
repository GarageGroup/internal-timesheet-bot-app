using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet.Test;

internal sealed class InMemoryAgentActionStore : IAgentActionStore
{
    public ConcurrentDictionary<(long UserId, string ActionId), AgentPendingAction> Actions { get; } = new();

    public ValueTask SaveAsync(AgentPendingAction action, CancellationToken cancellationToken)
    {
        Actions[(action.User.TelegramUserId, action.Id)] = action;
        order[(action.User.TelegramUserId, action.Id)] = Interlocked.Increment(ref lastOrder);
        return default;
    }

    // The actions are saved with growing numbers, so the latest one is known without a clock
    private readonly ConcurrentDictionary<(long UserId, string ActionId), long> order = new();

    private long lastOrder;

    public ValueTask<IReadOnlyList<string>> FindIdsAsync(long telegramUserId, CancellationToken cancellationToken)
        =>
        new(
            [
                .. Actions.Keys
                    .Where(key => key.UserId == telegramUserId)
                    .OrderByDescending(key => order.GetValueOrDefault(key))
                    .Select(static key => key.ActionId)
            ]);

    public ValueTask<AgentPendingAction?> TakeAsync(long telegramUserId, string actionId, CancellationToken cancellationToken)
        =>
        new(Actions.TryRemove((telegramUserId, actionId), out var action) ? action : null);
}
