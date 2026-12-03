using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

// The company rules of booking time that the agent applies, for example to meetings
internal interface IAgentRulesSource
{
    ValueTask<string> GetRulesAsync(CancellationToken cancellationToken);
}

// The rules packaged with the application. Another source, such as a Notion page, can replace it without other changes
internal sealed class PackagedAgentRulesSource : IAgentRulesSource
{
    internal const string RelativePath = "Prompts/TimesheetRules.md";

    private readonly Lazy<string> rules;

    internal PackagedAgentRulesSource(string? path = null)
        =>
        rules = new(() => File.ReadAllText(path ?? Path.Combine(AppContext.BaseDirectory, RelativePath)));

    public ValueTask<string> GetRulesAsync(CancellationToken cancellationToken)
        =>
        ValueTask.FromResult(rules.Value);
}
