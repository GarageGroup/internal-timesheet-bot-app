using System;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class AgentSignInRequest(AgentUserContext User, string UserDisplayName, string Locale, string SourceUpdateJson);

internal enum AgentSignInFailure
{
    None,

    // The link is unknown, expired or already used, or Microsoft Entra ID has rejected the code
    LinkInvalid,

    UserNotFound,

    TelegramUserAlreadyLinked,

    Unknown
}

// Pending is null if the sign-in could not be completed
internal sealed record class AgentSignInResult(AgentPendingSignIn? Pending, AgentSignInFailure Failure = AgentSignInFailure.None);

internal interface IAgentSignInService
{
    // Creates a one-time sign-in link bound to the Telegram user
    ValueTask<Uri> CreateSignInUrlAsync(AgentSignInRequest request, CancellationToken cancellationToken);

    // Remembers the Telegram message that shows the link, so that it can be removed after the sign-in
    ValueTask SetSignInMessageAsync(Uri signInUrl, int messageId, CancellationToken cancellationToken);

    // Returns the sign-in started by the link or null if the state is unknown or expired
    ValueTask<AgentPendingSignIn?> FindPendingAsync(string state, CancellationToken cancellationToken);

    // Exchanges the authorization code, binds the Telegram user to the user of the service and stores the refresh token
    ValueTask<AgentSignInResult> CompleteAsync(string state, string code, CancellationToken cancellationToken);

    ValueTask SignOutAsync(long telegramUserId, CancellationToken cancellationToken);
}
