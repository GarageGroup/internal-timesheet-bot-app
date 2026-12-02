using System;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra;
using GarageGroup.Infra.Telegram.Bot;

namespace GarageGroup.Internal.Timesheet;

// Does the same as the sign-in-user operation of the Timesheet API, which the Mini App calls
internal sealed class DataverseAgentUserBinder(
    IDataverseEntityGetSupplier entityGetApi,
    IDataverseEntitySetGetSupplier entitySetGetApi,
    IDataverseEntityUpdateSupplier entityUpdateApi,
    IBotUserApiSupplier botApi)
    : IAgentUserBinder
{
    private const string BotUserEntityPluralName = "gg_telegram_bot_users";

    private const string BotIdFieldName = "gg_bot_id";

    private const string ChatIdFieldName = "gg_chat_id";

    private const string SystemUserLookupFieldName = "_gg_systemuser_id_value";

    public async ValueTask<AgentUserBindingStatus> BindAsync(AgentUserBindingIn input, CancellationToken cancellationToken)
    {
        var systemUserResult = await entityGetApi.GetEntityAsync<SystemUserJson>(
            new(
                entityPluralName: "systemusers",
                entityKey: new DataverseAlternateKey("azureactivedirectoryobjectid", input.EntraObjectId.ToString("D")),
                selectFields: ["systemuserid", "yomifullname"]),
            cancellationToken).ConfigureAwait(false);

        if (systemUserResult.IsFailure && systemUserResult.FailureOrThrow().FailureCode is DataverseFailureCode.RecordNotFound)
        {
            return AgentUserBindingStatus.UserNotFound;
        }

        var systemUser = systemUserResult.SuccessOrThrow(static failure => failure.ToException()).Value;

        var botResult = await botApi.GetMeAsync(default, cancellationToken).ConfigureAwait(false);
        var bot = botResult.SuccessOrThrow(static failure => failure.ToException());

        var botId = bot.Id.ToString(CultureInfo.InvariantCulture);
        var chatId = input.TelegramUserId.ToString(CultureInfo.InvariantCulture);

        var bindingsResult = await entitySetGetApi.GetEntitySetAsync<BotUserBindingJson>(
            new(
                entityPluralName: BotUserEntityPluralName,
                selectFields: [SystemUserLookupFieldName],
                filter: $"{BotIdFieldName} eq '{botId}' and {ChatIdFieldName} eq '{chatId}' and statecode eq 0",
                top: 2),
            cancellationToken).ConfigureAwait(false);

        var bindings = bindingsResult.SuccessOrThrow(static failure => failure.ToException()).Value;

        // A Telegram user must not get access to the notifications and the settings of another user
        if (bindings.Length > 1 || (bindings.Length is 1 && bindings[0].SystemUserId != systemUser.SystemUserId))
        {
            return AgentUserBindingStatus.TelegramUserAlreadyLinked;
        }

        var botUser = new BotUserJson
        {
            BotId = botId,
            ChatId = chatId,
            Name = $"{bot.Username} - {systemUser.FullName}",
            UserLookupValue = $"/systemusers({systemUser.SystemUserId:D})",
            IsSignedOut = false
        };

        var updateResult = await entityUpdateApi.UpdateEntityAsync(
            new DataverseEntityUpdateIn<BotUserJson>(
                entityPluralName: BotUserEntityPluralName,
                entityKey: new DataverseAlternateKey(
                    [
                        new(SystemUserLookupFieldName, systemUser.SystemUserId.ToString("D")),
                        new(BotIdFieldName, $"'{botId}'")
                    ]),
                entityData: botUser)
            {
                OperationType = DataverseUpdateOperationType.Upsert
            },
            cancellationToken).ConfigureAwait(false);

        _ = updateResult.SuccessOrThrow(static failure => failure.ToException());
        return AgentUserBindingStatus.Bound;
    }

    private readonly record struct SystemUserJson
    {
        [JsonPropertyName("systemuserid")]
        public Guid SystemUserId { get; init; }

        [JsonPropertyName("yomifullname")]
        public string? FullName { get; init; }
    }

    private sealed record class BotUserBindingJson
    {
        [JsonPropertyName(SystemUserLookupFieldName)]
        public Guid SystemUserId { get; init; }
    }

    private sealed record class BotUserJson
    {
        [JsonPropertyName(BotIdFieldName)]
        public string? BotId { get; init; }

        [JsonPropertyName(ChatIdFieldName)]
        public string? ChatId { get; init; }

        [JsonPropertyName("gg_name")]
        public string? Name { get; init; }

        [JsonPropertyName("gg_systemuser_id@odata.bind")]
        public string? UserLookupValue { get; init; }

        [JsonPropertyName("gg_is_user_signed_out")]
        public bool IsSignedOut { get; init; }
    }
}
