using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal interface IAgentScheduledRequestSender
{
    ValueTask SendAsync(long telegramChatId, AgentRichHtml.Result message, CancellationToken cancellationToken);
}

internal sealed class AgentScheduledRequestSender(IBotApi botApi, ILogger<AgentScheduledRequestSender> logger) : IAgentScheduledRequestSender
{
    public async ValueTask SendAsync(long telegramChatId, AgentRichHtml.Result message, CancellationToken cancellationToken)
    {
        if (message.IsRich)
        {
            var richResult = await botApi.SendRichMessageAsync(
                new(telegramChatId, BotInputRichMessage.FromHtml(message.Html)), cancellationToken).ConfigureAwait(false);

            if (richResult.Fold(static _ => true, failure =>
                {
                    if (failure.FailureCode is not TelegramBotFailureCode.BadRequest)
                    {
                        return true;
                    }

                    logger.LogWarning(failure.ToException(), "Telegram has rejected a rich message. A regular message will be sent instead");
                    return false;
                }))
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
