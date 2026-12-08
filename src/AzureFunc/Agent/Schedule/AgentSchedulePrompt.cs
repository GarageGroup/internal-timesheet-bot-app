using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal static class AgentSchedulePrompt
{
    private static readonly Regex MarkerPattern = new(
        @"^\[\[Schedule:(start|end)\]\](?:\r?\n|\z)", RegexOptions.Multiline);

    internal static string Apply(string prompt, bool enabled, ILogger logger)
    {
        var markers = MarkerPattern.Matches(prompt);
        if (markers.Count is 0)
        {
            return prompt;
        }

        if (markers.Count is not 2 || markers[0].Groups[1].Value is not "start" || markers[1].Groups[1].Value is not "end")
        {
            logger.LogWarning("The agent system prompt has invalid schedule section markers");
            return prompt;
        }

        var start = markers[0];
        var end = markers[1];
        return enabled
            ? prompt.Remove(end.Index, end.Length).Remove(start.Index, start.Length)
            : prompt.Remove(start.Index, end.Index + end.Length - start.Index);
    }
}
