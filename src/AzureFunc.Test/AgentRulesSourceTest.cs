using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentRulesSourceTest
{
    [Fact]
    public static async Task BuildAsync_TemplateWithRulesPlaceholder_ExpectRulesInPrompt()
    {
        var provider = new AgentPromptProvider(
            new StaticAgentPromptSource("Start\n{{TimesheetRules}}\nEnd"), TimeZoneInfo.Utc, TimeProvider.System, new FakeRulesSource("Rule 1"));

        var actual = await provider.BuildAsync("ru", TestContext.Current.CancellationToken);

        Assert.Equal("Start\nRule 1\nEnd", actual);
    }

    [Fact]
    public static async Task BuildAsync_TemplateWithoutPlaceholder_ExpectRulesNotRead()
    {
        var rules = new FakeRulesSource("Rule 1");
        var provider = new AgentPromptProvider(new StaticAgentPromptSource("Only the prompt"), TimeZoneInfo.Utc, TimeProvider.System, rules);

        Assert.Equal("Only the prompt", await provider.BuildAsync("ru", TestContext.Current.CancellationToken));
        Assert.Equal(0, rules.Calls);
    }

    // The packaged prompt and rules must go together: the rules are applied to meetings only through the placeholder
    [Fact]
    public static async Task PackagedPromptAndRules_ExpectPlaceholderAndRulesOfDepartmentsAndMeetings()
    {
        Assert.Contains(AgentPromptProvider.RulesPlaceholder, AgentPromptProvider.ReadPackagedTemplate(), StringComparison.Ordinal);

        var rules = await new PackagedAgentRulesSource().GetRulesAsync(TestContext.Current.CancellationToken);

        Assert.Contains("Microsoft Business Solutions", rules, StringComparison.Ordinal);
        Assert.Contains("Prod meetings (MS + Y)", rules, StringComparison.Ordinal);
        Assert.Contains("get_my_profile", rules, StringComparison.Ordinal);
    }

    private sealed class FakeRulesSource(string rules) : IAgentRulesSource
    {
        public int Calls { get; private set; }

        public ValueTask<string> GetRulesAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(rules);
        }
    }
}
