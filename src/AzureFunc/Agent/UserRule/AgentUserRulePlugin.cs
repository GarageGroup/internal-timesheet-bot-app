using System;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;

namespace GarageGroup.Internal.Timesheet;

// The functions the model uses to change the rules of one user. They are not listed as functions without confirmation,
// so a rule is saved or deleted only after the user confirms its exact text with a button.
// This matters because a rule stays in the prompt of every later turn: a text from a meeting or an image
// that talks the model into saving a rule must not get there without the user seeing it
internal sealed class AgentUserRulePlugin(IAgentUserRuleStore store, long telegramUserId, TimeProvider timeProvider)
{
    internal const string PluginName = "Rules";

    internal const string SaveFunctionName = "save-user-rule";

    internal const string DeleteFunctionName = "delete-user-rule";

    internal const int MaxRuleCount = 20;

    internal const int MaxRuleLength = 300;

    internal static KernelPlugin Create(IAgentUserRuleStore store, long telegramUserId, TimeProvider timeProvider)
        =>
        KernelPluginFactory.CreateFromObject(new AgentUserRulePlugin(store, telegramUserId, timeProvider), PluginName);

    [KernelFunction(SaveFunctionName)]
    [Description(
        "Saves a standing rule of the user about their time entries and meetings. " +
        "Call it only when the user asks in their own message to remember something for the future.")]
    public async Task<string> SaveAsync(
        [Description("The rule as one complete sentence that is clear without the conversation, at most 300 characters")] string rule,
        CancellationToken cancellationToken)
    {
        var text = Normalize(rule);
        if (text.Length is 0)
        {
            throw new InvalidOperationException("The rule is empty.");
        }

        if (text.Length > MaxRuleLength)
        {
            throw new InvalidOperationException($"The rule is longer than {MaxRuleLength} characters. Ask the user to make it shorter.");
        }

        var rules = await store.GetAsync(telegramUserId, cancellationToken).ConfigureAwait(false);
        if (rules.Any(existing => string.Equals(existing.Text, text, StringComparison.OrdinalIgnoreCase)))
        {
            return "The user already has this rule. Nothing has been changed.";
        }

        if (rules.Count >= MaxRuleCount)
        {
            throw new InvalidOperationException(
                $"The user already has {MaxRuleCount} rules, which is the maximum. A rule must be deleted before another one is saved.");
        }

        await store.AddAsync(
            telegramUserId, new(Guid.NewGuid().ToString("N"), text, timeProvider.GetUtcNow()), cancellationToken).ConfigureAwait(false);

        return "The rule has been saved.";
    }

    [KernelFunction(DeleteFunctionName)]
    [Description("Deletes a saved rule of the user.")]
    public async Task<string> DeleteAsync(
        [Description("The identifier of the rule from the list of the saved rules")] string ruleId,
        CancellationToken cancellationToken)
    {
        var isDeleted = await store.DeleteAsync(telegramUserId, ruleId.Trim(), cancellationToken).ConfigureAwait(false);

        return isDeleted
            ? "The rule has been deleted."
            : throw new InvalidOperationException("The user has no rule with this identifier. It may have been deleted already.");
    }

    // A rule is one line of the prompt: line breaks and other control characters would let its text look like
    // a heading or a separate instruction
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        var isSpacePending = false;

        foreach (var symbol in text)
        {
            if (char.IsWhiteSpace(symbol) || char.IsControl(symbol))
            {
                isSpacePending = builder.Length > 0;
                continue;
            }

            if (isSpacePending)
            {
                _ = builder.Append(' ');
                isSpacePending = false;
            }

            _ = builder.Append(symbol);
        }

        return builder.ToString();
    }
}
