using System;
using System.Linq;
using System.Threading.Tasks;
using Azure;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduledRequestStoreTest
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public static void CreateId_TwoCalls_ExpectValidDistinctIds()
    {
        var first = AgentScheduledRequest.CreateId();
        var second = AgentScheduledRequest.CreateId();

        Assert.True(AgentScheduledRequest.IsValidId(first));
        Assert.True(AgentScheduledRequest.IsValidId(second));
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task AddAsync_IdWithHyphen_ExpectArgumentException(bool useTableStore)
    {
        IAgentScheduledRequestStore store = useTableStore ? new TableAgentScheduledRequestStore(null!) : new InMemoryAgentScheduledRequestStore();
        var request = CreateRequest("request-id");

        await Assert.ThrowsAsync<ArgumentException>("request", () => store.AddAsync(request, TestContext.Current.CancellationToken).AsTask());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task AddAsync_OnceScheduleWithoutDate_ExpectArgumentException(bool useTableStore)
    {
        IAgentScheduledRequestStore store = useTableStore ? new TableAgentScheduledRequestStore(null!) : new InMemoryAgentScheduledRequestStore();
        var request = CreateRequest("request") with { Schedule = new(AgentScheduleKind.Once, new(12, 0), "UTC") };

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            "request", () => store.AddAsync(request, TestContext.Current.CancellationToken).AsTask());

        Assert.StartsWith("Date is required for a once schedule.", exception.Message);
    }

    [Fact]
    public static async Task GetAsync_MultipleUsersAndCreationTimes_ExpectOnlyUserTasksInOrder()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        await store.AddAsync(CreateRequest("b"), TestContext.Current.CancellationToken);
        await store.AddAsync(CreateRequest("a"), TestContext.Current.CancellationToken);
        await store.AddAsync(CreateRequest("old") with { CreatedAt = Now.AddDays(-1) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateRequest("other", userId: 2), TestContext.Current.CancellationToken);

        var requests = await store.GetAsync(1, TestContext.Current.CancellationToken);

        Assert.Equal(["old", "a", "b"], requests.Select(static request => request.Id));
    }

    [Fact]
    public static async Task GetDueAsync_MixedTasks_ExpectEarliestDueTasksUpToLimit()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        await store.AddAsync(CreateRequest("now"), TestContext.Current.CancellationToken);
        await store.AddAsync(CreateRequest("earliest", userId: 2) with { NextRunAt = Now.AddHours(-2) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateRequest("older") with { NextRunAt = Now.AddHours(-1) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateRequest("paused") with { IsPaused = true, NextRunAt = Now.AddHours(-3) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateRequest("future") with { NextRunAt = Now.AddMinutes(1) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateRequest("unscheduled") with { NextRunAt = null }, TestContext.Current.CancellationToken);

        var limited = await store.GetDueAsync(Now, 2, TestContext.Current.CancellationToken);
        var all = await store.GetDueAsync(Now, 10, TestContext.Current.CancellationToken);

        Assert.Equal(["earliest", "older"], limited.Select(static request => request.Id));
        Assert.Equal(["earliest", "older", "now"], all.Select(static request => request.Id));
    }

    [Fact]
    public static async Task TryClaimAsync_SameVersionUsedTwice_ExpectOnlyFirstClaimToSucceed()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        await store.AddAsync(CreateRequest("request"), TestContext.Current.CancellationToken);
        var request = Assert.Single(await store.GetDueAsync(Now, 1, TestContext.Current.CancellationToken));
        var next = Now.AddDays(1);

        Assert.True(await store.TryClaimAsync(request, next, TestContext.Current.CancellationToken));
        Assert.False(await store.TryClaimAsync(request, next, TestContext.Current.CancellationToken));

        var stored = Assert.Single(await store.GetAsync(1, TestContext.Current.CancellationToken));
        Assert.Equal(next, stored.NextRunAt);
        Assert.NotEqual(request.Version, stored.Version);
    }

    [Fact]
    public static async Task TryClaimAsync_NoNextRun_ExpectTaskDeleted()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        await store.AddAsync(CreateRequest("request"), TestContext.Current.CancellationToken);
        var request = Assert.Single(await store.GetDueAsync(Now, 1, TestContext.Current.CancellationToken));

        Assert.True(await store.TryClaimAsync(request, null, TestContext.Current.CancellationToken));
        Assert.False(await store.TryClaimAsync(request, null, TestContext.Current.CancellationToken));
        Assert.Empty(await store.GetAsync(1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task TryClaimAsync_TaskWasPausedAfterRead_ExpectFalse()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        await store.AddAsync(CreateRequest("request"), TestContext.Current.CancellationToken);
        var request = Assert.Single(await store.GetDueAsync(Now, 1, TestContext.Current.CancellationToken));

        Assert.True(await store.SetPausedAsync(1, request.Id, true, null, TestContext.Current.CancellationToken));
        Assert.False(await store.TryClaimAsync(request, Now.AddDays(1), TestContext.Current.CancellationToken));

        var stored = Assert.Single(await store.GetAsync(1, TestContext.Current.CancellationToken));
        Assert.True(stored.IsPaused);
        Assert.Null(stored.NextRunAt);
    }

    [Fact]
    public static async Task UpdateAsync_StoredVersion_ExpectNewTextScheduleAndNextRun()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var cancellationToken = TestContext.Current.CancellationToken;
        await store.AddAsync(CreateRequest("request"), cancellationToken);
        var request = Assert.Single(await store.GetAsync(1, cancellationToken));
        var schedule = new AgentSchedule(AgentScheduleKind.Once, new(18, 30), "UTC") { Date = new(2026, 12, 9) };

        Assert.True(await store.UpdateAsync(
            request with { Text = "Changed request", Schedule = schedule, NextRunAt = Now.AddHours(1), IsPaused = true, TelegramChatId = 99 },
            cancellationToken));

        var stored = Assert.Single(await store.GetAsync(1, cancellationToken));
        Assert.Equal("Changed request", stored.Text);
        Assert.Equal(schedule, stored.Schedule);
        Assert.Equal(Now.AddHours(1), stored.NextRunAt);
        Assert.NotEqual(request.Version, stored.Version);

        // Only the text, the schedule and the next run are replaced
        Assert.False(stored.IsPaused);
        Assert.Equal(request.TelegramChatId, stored.TelegramChatId);
    }

    [Fact]
    public static async Task UpdateAsync_TaskWasClaimedOrDeletedAfterRead_ExpectFalse()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var cancellationToken = TestContext.Current.CancellationToken;
        await store.AddAsync(CreateRequest("request"), cancellationToken);
        var request = Assert.Single(await store.GetAsync(1, cancellationToken));

        Assert.True(await store.TryClaimAsync(request, Now.AddDays(1), cancellationToken));
        Assert.False(await store.UpdateAsync(request with { Text = "Changed request" }, cancellationToken));
        Assert.Equal("Synthetic request", Assert.Single(await store.GetAsync(1, cancellationToken)).Text);

        Assert.True(await store.DeleteAsync(1, "request", cancellationToken));
        Assert.False(await store.UpdateAsync(request with { Text = "Changed request" }, cancellationToken));
    }

    [Fact]
    public static async Task SetPausedAsync_TaskBelongsToOtherUser_ExpectFalse()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        await store.AddAsync(CreateRequest("request"), TestContext.Current.CancellationToken);

        Assert.False(await store.SetPausedAsync(2, "request", true, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task DeleteAsync_TaskBelongsToOtherUser_ExpectFalse()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        await store.AddAsync(CreateRequest("request"), TestContext.Current.CancellationToken);

        Assert.False(await store.DeleteAsync(2, "request", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Once")]
    [InlineData("Daily")]
    [InlineData("Weekly")]
    [InlineData("Monthly")]
    public static void ToEntity_AllScheduleKinds_ExpectStoredFormatsAndRoundTrip(string kindName)
    {
        var kind = Enum.Parse<AgentScheduleKind>(kindName);
        var schedule = new AgentSchedule(kind, new(8, 30), "UTC")
        {
            Date = kind is AgentScheduleKind.Once ? new DateOnly(2026, 1, 2) : null,
            EndDate = kind is AgentScheduleKind.Once ? null : new DateOnly(2026, 12, 31),
            DayOfMonth = kind is AgentScheduleKind.Monthly ? 31 : null,
            DaysOfWeek = kind is AgentScheduleKind.Weekly ? [DayOfWeek.Monday, DayOfWeek.Friday] : []
        };
        var request = new AgentScheduledRequest("request42", 42, 84, "Synthetic request", schedule, Now)
        {
            Locale = "en",
            IsPaused = kind is AgentScheduleKind.Daily,
            NextRunAt = kind is AgentScheduleKind.Daily ? null : Now.AddDays(1).ToOffset(TimeSpan.FromHours(2)),
            Version = "stored-version"
        };

        var entity = TableAgentScheduledRequestStore.ToEntity(request);
        entity.ETag = new ETag(request.Version!);

        Assert.Equal("42", entity.PartitionKey);
        Assert.Equal("request42", entity.RowKey);
        Assert.Equal(kindName, entity.GetString("Kind"));
        Assert.Equal("08:30", entity.GetString("Time"));
        Assert.Equal(kind is AgentScheduleKind.Once ? "2026-01-02" : null, entity.GetString("Date"));
        Assert.Equal(kind is AgentScheduleKind.Once ? null : "2026-12-31", entity.GetString("EndDate"));
        Assert.Equal(kind is AgentScheduleKind.Weekly ? "Monday,Friday" : "", entity.GetString("DaysOfWeek"));
        Assert.Equal(request.NextRunAt.HasValue, entity.ContainsKey("NextRunAt"));
        Assert.Equal(request.NextRunAt?.ToUniversalTime(), entity.GetDateTimeOffset("NextRunAt"));

        var restored = TableAgentScheduledRequestStore.FromEntity(entity);

        Assert.Equal(schedule.DaysOfWeek.ToArray(), restored.Schedule.DaysOfWeek.ToArray());
        Assert.Equal(request, restored with { Schedule = restored.Schedule with { DaysOfWeek = schedule.DaysOfWeek } });
        Assert.Equal(request.NextRunAt.HasValue ? TimeSpan.Zero : (TimeSpan?)null, restored.NextRunAt?.Offset);
    }

    [Theory]
    [InlineData("Text", null, typeof(FormatException))]
    [InlineData("Kind", "Unknown", typeof(ArgumentException))]
    [InlineData("Time", "8:30", typeof(FormatException))]
    [InlineData("Time", "08:15", typeof(FormatException))]
    public static void FromEntity_InvalidRow_ExpectException(string property, string? value, Type exceptionType)
    {
        var entity = TableAgentScheduledRequestStore.ToEntity(CreateRequest("request"));
        entity.ETag = new ETag("stored-version");
        if (value is null)
        {
            entity.Remove(property);
        }
        else
        {
            entity[property] = value;
        }

        Assert.Throws(exceptionType, () => { _ = TableAgentScheduledRequestStore.FromEntity(entity); });
    }

    [Theory]
    [InlineData("")]
    [InlineData("request/id")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public static async Task Mutations_InvalidRowKey_ExpectFalseWithoutStorage(string requestId)
    {
        // Any attempt to initialize or use the table fails because there is no client.
        var store = new TableAgentScheduledRequestStore(null!);
        var request = CreateRequest(requestId) with { Version = "stored-version" };
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.False(await store.DeleteAsync(request.TelegramUserId, requestId, cancellationToken));
        Assert.False(await store.SetPausedAsync(request.TelegramUserId, requestId, true, null, cancellationToken));
        Assert.False(await store.TryClaimAsync(request, Now.AddDays(1), cancellationToken));
        Assert.False(await store.TryClaimAsync(request, null, cancellationToken));
        Assert.False(await store.UpdateAsync(request, cancellationToken));
    }

    [Fact]
    public static async Task Mutations_InvalidId_ExpectFalseInMemory()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var request = CreateRequest("request-id") with { Version = "stored-version" };
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.False(await store.DeleteAsync(request.TelegramUserId, request.Id, cancellationToken));
        Assert.False(await store.SetPausedAsync(request.TelegramUserId, request.Id, true, null, cancellationToken));
        Assert.False(await store.TryClaimAsync(request, Now.AddDays(1), cancellationToken));
        Assert.False(await store.UpdateAsync(request, cancellationToken));
    }

    private static AgentScheduledRequest CreateRequest(string id, long userId = 1)
        =>
        new(id, userId, userId, "Synthetic request", new(AgentScheduleKind.Daily, new(12, 0), "UTC"), Now)
        {
            NextRunAt = Now
        };
}
