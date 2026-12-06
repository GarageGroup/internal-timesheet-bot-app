using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

// Keeps the objects returned by the tools between restarts of the bot and between its instances.
// The model takes identifiers from the stored conversation, so their names must outlive the process as well
internal interface IAgentEntityStore
{
    ValueTask SaveAsync(long telegramUserId, IReadOnlyCollection<KeyValuePair<string, AgentEntity>> entities, CancellationToken cancellationToken);

    ValueTask<AgentEntity?> FindAsync(long telegramUserId, string id, CancellationToken cancellationToken);
}
