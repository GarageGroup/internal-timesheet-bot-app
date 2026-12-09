using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;

namespace GarageGroup.Internal.Timesheet;

internal interface IAgentScheduledTaskSender
{
    ValueTask SendAsync(long telegramChatId, AgentRichHtml.Result message, CancellationToken cancellationToken);
}

internal sealed class AgentScheduledTaskSender(IBotApi botApi) : IAgentScheduledTaskSender
{
    public async ValueTask SendAsync(long telegramChatId, AgentRichHtml.Result message, CancellationToken cancellationToken)
    {
        if (message.IsRich)
        {
            var richResult = await botApi.SendRichMessageAsync(
                new(telegramChatId, BotInputRichMessage.FromHtml(message.Html)), cancellationToken).ConfigureAwait(false);

            if (richResult.Fold(static _ => true, static failure => failure.FailureCode is not TelegramBotFailureCode.BadRequest))
            {
                _ = richResult.SuccessOrThrow(static failure => failure.ToException());
                return;
            }
        }

        var parts = message.IsRich
            ? AgentRichHtml.SplitFallback(AgentRichHtml.ToFallback(message.Html))
            : [message.Html];

        foreach (var part in parts)
        {
            var result = await botApi.SendMessageAsync(
                new(telegramChatId, part)
                {
                    ParseMode = BotParseMode.Html,
                    DisableWebPagePreview = true
                },
                cancellationToken).ConfigureAwait(false);

            _ = result.SuccessOrThrow(static failure => failure.ToException());
        }
    }
}
