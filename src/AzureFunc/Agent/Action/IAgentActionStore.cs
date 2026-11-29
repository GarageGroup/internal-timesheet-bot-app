using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

internal interface IAgentActionStore
{
    ValueTask SaveAsync(AgentPendingAction action, CancellationToken cancellationToken);

    // Removes the action and returns it. Only one caller gets the action, so it cannot be executed twice
    ValueTask<AgentPendingAction?> TakeAsync(long telegramUserId, string actionId, CancellationToken cancellationToken);

    // Returns the identifiers of the actions of the user that wait for the confirmation, the latest one first
    ValueTask<IReadOnlyList<string>> FindIdsAsync(long telegramUserId, CancellationToken cancellationToken);
}
