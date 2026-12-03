using System;
using GarageGroup.Infra.Telegram.Bot;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class AgentUserRulesCommandIn : IChatCommandIn<Unit>
{
    public static string Type { get; } = "AgentUserRules";
}

internal sealed record class AgentUserRulesClearCommandIn : IChatCommandIn<Unit>
{
    public static string Type { get; } = "AgentUserRulesClear";
}
