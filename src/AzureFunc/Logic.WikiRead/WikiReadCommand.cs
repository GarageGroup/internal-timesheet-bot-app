using System;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;

namespace GarageGroup.Internal.Timesheet;

internal sealed class WikiReadCommand(YandexConnectService yandex, YandexConnectStore? connections, YandexConnectOption? option) : IChatCommand<WikiReadCommandIn, Unit>
{
    public async ValueTask<ChatCommandResult<Unit>> SendAsync(
        ChatCommandRequest<WikiReadCommandIn, Unit> request, CancellationToken cancellationToken)
    {
        var context = request.Context;
        var parts = context.Update.Message?.Text?.Split(
            (char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var slug = parts is { Length: 2 } ? parts[1] : null;
        var reply = await yandex.ReadAsync(context.Update, slug, cancellationToken).ConfigureAwait(false);
        var localizer = context.GetLocalizer(AgentMessageResource.BaseName);

        if (reply.Status == YandexConnectStatus.Reconnect && connections is not null &&
            YandexConnectService.FindSenderId(option, context.Update) is { } userId)
        {
            await YandexConnectCommand.SendButtonAsync(context, connections, userId, cancellationToken).ConfigureAwait(false);
            return context.CreateCompleteResult<Unit>(default);
        }

        var text = reply.Text ?? localizer[reply.Status switch
        {
            YandexConnectStatus.Unavailable => "WikiPilotUnavailable",
            YandexConnectStatus.Usage => "WikiPilotUsage",
            YandexConnectStatus.Reconnect => "WikiPilotReconnect",
            YandexConnectStatus.PageUnavailable => "WikiPilotPageUnavailable",
            _ => "WikiPilotFailed"
        }].Value;

        for (var start = 0; start < text.Length;)
        {
            var length = Math.Min(4000, text.Length - start);
            if (start + length < text.Length && char.IsHighSurrogate(text[start + length - 1]))
            {
                length--;
            }

            _ = await context.Api.SendMessageAsync(
                new(text.Substring(start, length)) { DisableWebPagePreview = true },
                cancellationToken).ConfigureAwait(false);
            start += length;
        }

        return context.CreateCompleteResult<Unit>(default);
    }
}

internal sealed record class WikiReadCommandIn : IChatCommandIn<Unit>
{
    public static string Type { get; } = "WikiRead";
}
