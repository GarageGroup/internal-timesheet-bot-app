using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;

namespace GarageGroup.Internal.Timesheet;

internal sealed class YandexConnectCommand(YandexConnectOption? yandex, YandexConnectStore? connections) : IChatCommand<YandexConnectCommandIn, Unit>
{
    public async ValueTask<ChatCommandResult<Unit>> SendAsync(
        ChatCommandRequest<YandexConnectCommandIn, Unit> request, CancellationToken cancellationToken)
    {
        var context = request.Context;
        if (connections is not null && YandexConnectService.FindUser(yandex, context.Update) is { } user)
        {
            await SendButtonAsync(context, connections, user, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var localizer = context.GetLocalizer(AgentMessageResource.BaseName);
            _ = await context.Api.SendMessageAsync(new(localizer["WikiPilotUnavailable"]) { DisableWebPagePreview = true }, cancellationToken)
                .ConfigureAwait(false);
        }

        return context.CreateCompleteResult<Unit>(default);
    }

    internal static async Task SendButtonAsync(IChatContext context, YandexConnectStore store, YandexConnectUser user, CancellationToken cancellationToken)
    {
        var localizer = context.GetLocalizer(AgentMessageResource.BaseName);
        var locale = AgentSignInPage.GetLocale(context.Update.Message?.From?.LanguageCode ?? CultureInfo.CurrentUICulture.Name);
        var link = await store.CreateLinkAsync(user.TelegramUserId, context.Update.Chat.Id, locale, cancellationToken).ConfigureAwait(false);
        _ = await context.Api.SendMessageAsync(new(localizer["YandexConnectPrompt"])
        {
            DisableWebPagePreview = true,
            ReplyMarkup = new BotInlineKeyboardMarkup
            {
                InlineKeyboard = [[new(localizer["YandexConnectButton"]) { Url = link.AbsoluteUri }]]
            }
        }, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed record class YandexConnectCommandIn : IChatCommandIn<Unit>
{
    public static string Type { get; } = "YandexConnect";
}
