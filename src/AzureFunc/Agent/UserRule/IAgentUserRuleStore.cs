using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

// A standing wish of the user about how the agent works with the time entries and meetings of this user,
// for example the project and the comment of the time entry for a certain meeting
internal sealed record class AgentUserRule(string Id, string Text, DateTimeOffset CreatedAt);

internal interface IAgentUserRuleStore
{
    // Returns the rules of the user, the oldest one first
    ValueTask<IReadOnlyList<AgentUserRule>> GetAsync(long telegramUserId, CancellationToken cancellationToken);

    ValueTask AddAsync(long telegramUserId, AgentUserRule rule, CancellationToken cancellationToken);

    // Returns false if the user has no rule with this identifier
    ValueTask<bool> DeleteAsync(long telegramUserId, string ruleId, CancellationToken cancellationToken);

    // Removes all the rules of the user and returns their number
    ValueTask<int> ClearAsync(long telegramUserId, CancellationToken cancellationToken);
}
