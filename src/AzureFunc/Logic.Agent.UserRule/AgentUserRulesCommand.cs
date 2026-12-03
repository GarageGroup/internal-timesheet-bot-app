using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Localization;

namespace GarageGroup.Internal.Timesheet;

using static AgentMessageResource;

// Shows the rules the user has saved for the agent. The list is read from the storage and is not written by the model,
// so the user sees exactly what is added to the prompt
internal sealed class AgentUserRulesCommand(AgentChatFeature chatFeature) : IChatCommand<AgentUserRulesCommandIn, Unit>
{
    public async ValueTask<ChatCommandResult<Unit>> SendAsync(
        ChatCommandRequest<AgentUserRulesCommandIn, Unit> request, CancellationToken cancellationToken)
    {
        var localizer = request.Context.GetLocalizer(BaseName);

        var update = request.Context.Update;
        var userId = update.Message?.From?.Id ?? update.User.Id;

        var rules = await chatFeature.UserRules.GetAsync(userId, cancellationToken).ConfigureAwait(false);

        // The text of a rule is written by the model, so Telegram must not request the pages of the links in it
        _ = await request.Context.Api.SendMessageAsync(
            new(BuildHtml(rules, localizer))
            {
                ParseMode = BotParseMode.Html,
                DisableWebPagePreview = true
            },
            cancellationToken).ConfigureAwait(false);
        return request.Context.CreateCompleteResult<Unit>(default);
    }

    internal static string BuildHtml(IReadOnlyList<AgentUserRule> rules, IStringLocalizer localizer)
    {
        if (rules.Count is 0)
        {
            return localizer[UserRulesEmpty];
        }

        var builder = new StringBuilder("<b>").Append(WebUtility.HtmlEncode(localizer[UserRulesTitle])).Append("</b>\n");

        for (var index = 0; index < rules.Count; index++)
        {
            _ = builder.Append('\n').Append(index + 1).Append(". ").Append(WebUtility.HtmlEncode(rules[index].Text));
        }

        return builder.Append("\n\n").Append(localizer[UserRulesHint]).ToString();
    }
}

// Removes all the rules of the user without the model: this works even if a saved rule makes the agent answer badly
internal sealed class AgentUserRulesClearCommand(AgentChatFeature chatFeature) : IChatCommand<AgentUserRulesClearCommandIn, Unit>
{
    public async ValueTask<ChatCommandResult<Unit>> SendAsync(
        ChatCommandRequest<AgentUserRulesClearCommandIn, Unit> request, CancellationToken cancellationToken)
    {
        var localizer = request.Context.GetLocalizer(BaseName);

        var update = request.Context.Update;
        var userId = update.Message?.From?.Id ?? update.User.Id;

        var count = await chatFeature.UserRules.ClearAsync(userId, cancellationToken).ConfigureAwait(false);

        _ = await request.Context.Api.SendHtmlModeTextAsync(
            localizer[count > 0 ? UserRulesCleared : UserRulesEmpty], cancellationToken).ConfigureAwait(false);

        return request.Context.CreateCompleteResult<Unit>(default);
    }
}
