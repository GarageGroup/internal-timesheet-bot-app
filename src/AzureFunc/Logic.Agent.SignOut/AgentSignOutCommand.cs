using System;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

// Removes the stored refresh token of the Telegram user, so the agent can no longer act on the user's behalf,
// and marks the user as signed out in Dataverse, as the sign-out-user operation of the Timesheet API does for the Mini App
internal sealed class AgentSignOutCommand(AgentChatFeature chatFeature, IUserUnauthorizeSupplier authorizationApi)
    : IChatCommand<AgentSignOutCommandIn, Unit>
{
    public async ValueTask<ChatCommandResult<Unit>> SendAsync(
        ChatCommandRequest<AgentSignOutCommandIn, Unit> request, CancellationToken cancellationToken)
    {
        var localizer = request.Context.GetLocalizer(AgentMessageResource.BaseName);

        var update = request.Context.Update;
        var userId = update.Message?.From?.Id ?? update.User.Id;

        if (chatFeature.SignIn is not null)
        {
            await chatFeature.SignIn.SignOutAsync(userId, cancellationToken).ConfigureAwait(false);
        }

        await MarkSignedOutAsync(request.Context, userId, cancellationToken).ConfigureAwait(false);

        CultureMiddleware.Invalidate(request.Context.Update.Chat.Id);

        _ = await request.Context.Api.SendHtmlModeTextAndRemoveReplyKeyboardAsync(
            localizer[AgentMessageResource.SignedOut], cancellationToken).ConfigureAwait(false);

        return request.Context.CreateCompleteResult<Unit>(default);
    }

    // The token is already removed, so a failure here must not prevent the user from signing out
    private async ValueTask MarkSignedOutAsync(IChatContext context, long userId, CancellationToken cancellationToken)
    {
        try
        {
            var bot = await context.Api.GetMeAsync(cancellationToken).ConfigureAwait(false);

            // The sign-in stores the Telegram user identifier as the chat identifier of the bot user
            var result = await authorizationApi.UnauthorizeAsync(new(botId: bot.Id, chatId: userId), cancellationToken).ConfigureAwait(false);
            _ = result.SuccessOrThrow(static failure => failure.ToException());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            context.GetLogger<AgentSignOutCommand>().LogError(
                exception, "Failed to mark the Telegram user {userId} as signed out in Dataverse", userId);
        }
    }
}
