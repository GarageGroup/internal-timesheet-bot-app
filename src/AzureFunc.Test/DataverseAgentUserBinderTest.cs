using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra;
using GarageGroup.Infra.Telegram.Bot;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class DataverseAgentUserBinderTest
{
    private const string SystemUserId = "0b6f2f0e-52d5-4c1c-9a3e-2f1c7d8e9a10";

    private const string AnotherSystemUserId = "c2a4e6f8-1b3d-4f5a-8c7e-9d0b1a2c3e4f";

    private static readonly AgentUserBindingIn Input = new(new("6f1d2c3b-4a5e-4f60-8172-93a4b5c6d7e8"), TelegramUserId: 15);

    [Theory]
    [InlineData("[]")]
    [InlineData($$"""[{"_gg_systemuser_id_value":"{{SystemUserId}}"}]""")]
    public static async Task BindAsync_TelegramUserIsFreeOrBoundToTheSameUser_ExpectUpsertedBotUser(string bindingsJson)
    {
        var api = new FakeDataverseApi { BindingsJson = bindingsJson };
        var binder = CreateBinder(api);

        var actual = await binder.BindAsync(Input, TestContext.Current.CancellationToken);

        Assert.Equal(AgentUserBindingStatus.Bound, actual);

        var systemUserRequest = Assert.Single(api.GetRequests);
        Assert.Equal("systemusers", systemUserRequest.EntityPluralName);
        Assert.Equal("azureactivedirectoryobjectid=6f1d2c3b-4a5e-4f60-8172-93a4b5c6d7e8", systemUserRequest.EntityKey.Value);

        var bindingsRequest = Assert.Single(api.SetGetRequests);
        Assert.Equal("gg_telegram_bot_users", bindingsRequest.EntityPluralName);
        Assert.Equal("gg_bot_id eq '777' and gg_chat_id eq '15' and statecode eq 0", bindingsRequest.Filter);

        var (entityPluralName, entityKey, operationType, entityJson) = Assert.Single(api.UpdateRequests);
        Assert.Equal("gg_telegram_bot_users", entityPluralName);
        Assert.Equal($"_gg_systemuser_id_value={SystemUserId},gg_bot_id='777'", entityKey);
        Assert.Equal(DataverseUpdateOperationType.Upsert, operationType);

        using var entity = JsonDocument.Parse(entityJson);
        Assert.Equal("777", entity.RootElement.GetProperty("gg_bot_id").GetString());
        Assert.Equal("15", entity.RootElement.GetProperty("gg_chat_id").GetString());
        Assert.Equal("timesheet_test_bot - Ivan Petrov", entity.RootElement.GetProperty("gg_name").GetString());
        Assert.Equal($"/systemusers({SystemUserId})", entity.RootElement.GetProperty("gg_systemuser_id@odata.bind").GetString());
        Assert.False(entity.RootElement.GetProperty("gg_is_user_signed_out").GetBoolean());
    }

    [Fact]
    public static async Task BindAsync_SystemUserIsNotFound_ExpectUserNotFoundAndNoUpdate()
    {
        var api = new FakeDataverseApi { SystemUserFailure = DataverseFailureCode.RecordNotFound };
        var binder = CreateBinder(api);

        var actual = await binder.BindAsync(Input, TestContext.Current.CancellationToken);

        Assert.Equal(AgentUserBindingStatus.UserNotFound, actual);
        Assert.Empty(api.SetGetRequests);
        Assert.Empty(api.UpdateRequests);
    }

    [Theory]
    [InlineData($$"""[{"_gg_systemuser_id_value":"{{AnotherSystemUserId}}"}]""")]
    [InlineData($$"""[{"_gg_systemuser_id_value":"{{SystemUserId}}"},{"_gg_systemuser_id_value":"{{AnotherSystemUserId}}"}]""")]
    public static async Task BindAsync_TelegramUserIsBoundToAnotherUser_ExpectAlreadyLinkedAndNoUpdate(string bindingsJson)
    {
        var api = new FakeDataverseApi { BindingsJson = bindingsJson };
        var binder = CreateBinder(api);

        var actual = await binder.BindAsync(Input, TestContext.Current.CancellationToken);

        Assert.Equal(AgentUserBindingStatus.TelegramUserAlreadyLinked, actual);
        Assert.Empty(api.UpdateRequests);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public static async Task BindAsync_DataverseFails_ExpectException(bool systemUserFails, bool updateFails)
    {
        var api = new FakeDataverseApi
        {
            SystemUserFailure = systemUserFails ? DataverseFailureCode.Throttling : null,
            UpdateFailure = updateFails ? DataverseFailureCode.Throttling : null
        };
        var binder = CreateBinder(api);

        _ = await Assert.ThrowsAnyAsync<Exception>(async () => await binder.BindAsync(Input, TestContext.Current.CancellationToken));
    }

    private static DataverseAgentUserBinder CreateBinder(FakeDataverseApi api)
        =>
        new(api, api, api, new FakeBotApi());

    private sealed class FakeBotApi : IBotUserApiSupplier
    {
        public ValueTask<Result<BotUser, Failure<TelegramBotFailureCode>>> GetMeAsync(Unit input, CancellationToken cancellationToken)
            =>
            new(new BotUser(id: 777, isBot: true, firstName: "Timesheet") { Username = "timesheet_test_bot" });
    }

    private sealed class FakeDataverseApi : IDataverseEntityGetSupplier, IDataverseEntitySetGetSupplier, IDataverseEntityUpdateSupplier
    {
        internal string BindingsJson { get; init; } = "[]";

        internal DataverseFailureCode? SystemUserFailure { get; init; }

        internal DataverseFailureCode? UpdateFailure { get; init; }

        internal List<DataverseEntityGetIn> GetRequests { get; } = [];

        internal List<DataverseEntitySetGetIn> SetGetRequests { get; } = [];

        internal List<(string EntityPluralName, string EntityKey, DataverseUpdateOperationType OperationType, string EntityJson)> UpdateRequests { get; } = [];

        public ValueTask<Result<DataverseEntityGetOut<TJson>, Failure<DataverseFailureCode>>> GetEntityAsync<TJson>(
            DataverseEntityGetIn input, CancellationToken cancellationToken = default)
        {
            GetRequests.Add(input);

            if (SystemUserFailure is DataverseFailureCode failureCode)
            {
                return new(Failure.Create(failureCode, "failure"));
            }

            var json = $$"""{"systemuserid":"{{SystemUserId}}","yomifullname":"Ivan Petrov"}""";
            return new(new DataverseEntityGetOut<TJson>(JsonSerializer.Deserialize<TJson>(json)));
        }

        public ValueTask<Result<DataverseEntitySetGetOut<TJson>, Failure<DataverseFailureCode>>> GetEntitySetAsync<TJson>(
            DataverseEntitySetGetIn input, CancellationToken cancellationToken = default)
        {
            SetGetRequests.Add(input);
            return new(new DataverseEntitySetGetOut<TJson>(JsonSerializer.Deserialize<TJson[]>(BindingsJson)));
        }

        public ValueTask<Result<DataverseEntityUpdateOut<TOutJson>, Failure<DataverseFailureCode>>> UpdateEntityAsync<TInJson, TOutJson>(
            DataverseEntityUpdateIn<TInJson> input, CancellationToken cancellationToken = default)
            where TInJson : notnull
            =>
            throw new NotSupportedException();

        public ValueTask<Result<Unit, Failure<DataverseFailureCode>>> UpdateEntityAsync<TInJson>(
            DataverseEntityUpdateIn<TInJson> input, CancellationToken cancellationToken = default)
            where TInJson : notnull
        {
            if (UpdateFailure is DataverseFailureCode failureCode)
            {
                return new(Failure.Create(failureCode, "failure"));
            }

            UpdateRequests.Add(
                (input.EntityPluralName, input.EntityKey.Value, input.OperationType, JsonSerializer.Serialize(input.EntityData)));

            return new(Result.Success<Unit>(default));
        }
    }
}
