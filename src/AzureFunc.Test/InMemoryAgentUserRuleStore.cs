using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet.Test;

internal sealed class InMemoryAgentUserRuleStore : IAgentUserRuleStore
{
    public List<(long UserId, AgentUserRule Rule)> Rules { get; } = [];

    public ValueTask<IReadOnlyList<AgentUserRule>> GetAsync(long telegramUserId, CancellationToken cancellationToken)
        =>
        new([.. Rules.Where(item => item.UserId == telegramUserId).Select(static item => item.Rule)]);

    public ValueTask AddAsync(long telegramUserId, AgentUserRule rule, CancellationToken cancellationToken)
    {
        Rules.Add((telegramUserId, rule));
        return default;
    }

    public ValueTask<bool> DeleteAsync(long telegramUserId, string ruleId, CancellationToken cancellationToken)
        =>
        new(Rules.RemoveAll(item => item.UserId == telegramUserId && item.Rule.Id == ruleId) > 0);

    public ValueTask<int> ClearAsync(long telegramUserId, CancellationToken cancellationToken)
        =>
        new(Rules.RemoveAll(item => item.UserId == telegramUserId));
}
