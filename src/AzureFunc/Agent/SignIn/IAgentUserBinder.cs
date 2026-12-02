using System;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

internal enum AgentUserBindingStatus
{
    Bound,

    // The Microsoft Entra ID user is not a user of the time tracking service
    UserNotFound,

    // The Telegram user is bound to another user of the time tracking service
    TelegramUserAlreadyLinked
}

internal sealed record class AgentUserBindingIn(Guid EntraObjectId, long TelegramUserId);

// Binds the Telegram user to the user of the time tracking service: the same record the Mini App sign-in creates.
// The bot reads the user settings from it, and the service uses it to update the profile and to send notifications
internal interface IAgentUserBinder
{
    ValueTask<AgentUserBindingStatus> BindAsync(AgentUserBindingIn input, CancellationToken cancellationToken);
}
