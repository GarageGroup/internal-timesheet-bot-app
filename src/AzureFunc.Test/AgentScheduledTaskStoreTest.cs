using System;
using System.Linq;
using System.Threading.Tasks;
using Azure;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduledTaskStoreTest
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public static void CreateId_TwoCalls_ExpectValidDistinctIds()
    {
        var first = AgentScheduledTask.CreateId();
        var second = AgentScheduledTask.CreateId();

        Assert.True(AgentScheduledTask.IsValidId(first));
        Assert.True(AgentScheduledTask.IsValidId(second));
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task AddAsync_IdWithHyphen_ExpectArgumentException(bool useTableStore)
    {
        IAgentScheduledTaskStore store = useTableStore ? new TableAgentScheduledTaskStore(null!) : new InMemoryAgentScheduledTaskStore();
        var task = CreateTask("task-id");

        await Assert.ThrowsAsync<ArgumentException>("task", () => store.AddAsync(task, TestContext.Current.CancellationToken).AsTask());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task AddAsync_OnceScheduleWithoutDate_ExpectArgumentException(bool useTableStore)
    {
        IAgentScheduledTaskStore store = useTableStore ? new TableAgentScheduledTaskStore(null!) : new InMemoryAgentScheduledTaskStore();
        var task = CreateTask("task") with { Schedule = new(AgentScheduleKind.Once, new(12, 0), "UTC") };

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            "task", () => store.AddAsync(task, TestContext.Current.CancellationToken).AsTask());

        Assert.StartsWith("Date is required for a once schedule.", exception.Message);
    }

    [Fact]
    public static async Task GetAsync_MultipleUsersAndCreationTimes_ExpectOnlyUserTasksInOrder()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        await store.AddAsync(CreateTask("b"), TestContext.Current.CancellationToken);
        await store.AddAsync(CreateTask("a"), TestContext.Current.CancellationToken);
        await store.AddAsync(CreateTask("old") with { CreatedAt = Now.AddDays(-1) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateTask("other", userId: 2), TestContext.Current.CancellationToken);

        var tasks = await store.GetAsync(1, TestContext.Current.CancellationToken);

        Assert.Equal(["old", "a", "b"], tasks.Select(static task => task.Id));
    }

    [Fact]
    public static async Task GetDueAsync_MixedTasks_ExpectEarliestDueTasksUpToLimit()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        await store.AddAsync(CreateTask("now"), TestContext.Current.CancellationToken);
        await store.AddAsync(CreateTask("earliest", userId: 2) with { NextRunAt = Now.AddHours(-2) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateTask("older") with { NextRunAt = Now.AddHours(-1) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateTask("paused") with { IsPaused = true, NextRunAt = Now.AddHours(-3) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateTask("future") with { NextRunAt = Now.AddMinutes(1) }, TestContext.Current.CancellationToken);
        await store.AddAsync(CreateTask("unscheduled") with { NextRunAt = null }, TestContext.Current.CancellationToken);

        var limited = await store.GetDueAsync(Now, 2, TestContext.Current.CancellationToken);
        var all = await store.GetDueAsync(Now, 10, TestContext.Current.CancellationToken);

        Assert.Equal(["earliest", "older"], limited.Select(static task => task.Id));
        Assert.Equal(["earliest", "older", "now"], all.Select(static task => task.Id));
    }

    [Fact]
    public static async Task TryClaimAsync_SameVersionUsedTwice_ExpectOnlyFirstClaimToSucceed()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        await store.AddAsync(CreateTask("task"), TestContext.Current.CancellationToken);
        var task = Assert.Single(await store.GetDueAsync(Now, 1, TestContext.Current.CancellationToken));
        var next = Now.AddDays(1);

        Assert.True(await store.TryClaimAsync(task, next, TestContext.Current.CancellationToken));
        Assert.False(await store.TryClaimAsync(task, next, TestContext.Current.CancellationToken));

        var stored = Assert.Single(await store.GetAsync(1, TestContext.Current.CancellationToken));
        Assert.Equal(next, stored.NextRunAt);
        Assert.NotEqual(task.Version, stored.Version);
    }

    [Fact]
    public static async Task TryClaimAsync_NoNextRun_ExpectTaskDeleted()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        await store.AddAsync(CreateTask("task"), TestContext.Current.CancellationToken);
        var task = Assert.Single(await store.GetDueAsync(Now, 1, TestContext.Current.CancellationToken));

        Assert.True(await store.TryClaimAsync(task, null, TestContext.Current.CancellationToken));
        Assert.False(await store.TryClaimAsync(task, null, TestContext.Current.CancellationToken));
        Assert.Empty(await store.GetAsync(1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task TryClaimAsync_TaskWasPausedAfterRead_ExpectFalse()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        await store.AddAsync(CreateTask("task"), TestContext.Current.CancellationToken);
        var task = Assert.Single(await store.GetDueAsync(Now, 1, TestContext.Current.CancellationToken));

        Assert.True(await store.SetPausedAsync(1, task.Id, true, null, TestContext.Current.CancellationToken));
        Assert.False(await store.TryClaimAsync(task, Now.AddDays(1), TestContext.Current.CancellationToken));

        var stored = Assert.Single(await store.GetAsync(1, TestContext.Current.CancellationToken));
        Assert.True(stored.IsPaused);
        Assert.Null(stored.NextRunAt);
    }

    [Fact]
    public static async Task UpdateAsync_StoredVersion_ExpectNewTextScheduleAndNextRun()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var cancellationToken = TestContext.Current.CancellationToken;
        await store.AddAsync(CreateTask("task"), cancellationToken);
        var task = Assert.Single(await store.GetAsync(1, cancellationToken));
        var schedule = new AgentSchedule(AgentScheduleKind.Once, new(18, 30), "UTC") { Date = new(2026, 12, 9) };

        Assert.True(await store.UpdateAsync(
            task with { Text = "Changed task", Schedule = schedule, NextRunAt = Now.AddHours(1), IsPaused = true, TelegramChatId = 99 },
            cancellationToken));

        var stored = Assert.Single(await store.GetAsync(1, cancellationToken));
        Assert.Equal("Changed task", stored.Text);
        Assert.Equal(schedule, stored.Schedule);
        Assert.Equal(Now.AddHours(1), stored.NextRunAt);
        Assert.NotEqual(task.Version, stored.Version);

        // Only the text, the schedule and the next run are replaced
        Assert.False(stored.IsPaused);
        Assert.Equal(task.TelegramChatId, stored.TelegramChatId);
    }

    [Fact]
    public static async Task UpdateAsync_TaskWasClaimedOrDeletedAfterRead_ExpectFalse()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var cancellationToken = TestContext.Current.CancellationToken;
        await store.AddAsync(CreateTask("task"), cancellationToken);
        var task = Assert.Single(await store.GetAsync(1, cancellationToken));

        Assert.True(await store.TryClaimAsync(task, Now.AddDays(1), cancellationToken));
        Assert.False(await store.UpdateAsync(task with { Text = "Changed task" }, cancellationToken));
        Assert.Equal("Synthetic task", Assert.Single(await store.GetAsync(1, cancellationToken)).Text);

        Assert.True(await store.DeleteAsync(1, "task", cancellationToken));
        Assert.False(await store.UpdateAsync(task with { Text = "Changed task" }, cancellationToken));
    }

    [Fact]
    public static async Task SetPausedAsync_TaskBelongsToOtherUser_ExpectFalse()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        await store.AddAsync(CreateTask("task"), TestContext.Current.CancellationToken);

        Assert.False(await store.SetPausedAsync(2, "task", true, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task DeleteAsync_TaskBelongsToOtherUser_ExpectFalse()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        await store.AddAsync(CreateTask("task"), TestContext.Current.CancellationToken);

        Assert.False(await store.DeleteAsync(2, "task", TestContext.Current.CancellationToken));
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
        var task = new AgentScheduledTask("task42", 42, 84, "Synthetic task", schedule, Now)
        {
            Locale = "en",
            IsPaused = kind is AgentScheduleKind.Daily,
            NextRunAt = kind is AgentScheduleKind.Daily ? null : Now.AddDays(1).ToOffset(TimeSpan.FromHours(2)),
            Version = "stored-version"
        };

        var entity = TableAgentScheduledTaskStore.ToEntity(task);
        entity.ETag = new ETag(task.Version!);

        Assert.Equal("42", entity.PartitionKey);
        Assert.Equal("task42", entity.RowKey);
        Assert.Equal(kindName, entity.GetString("Kind"));
        Assert.Equal("08:30", entity.GetString("Time"));
        Assert.Equal(kind is AgentScheduleKind.Once ? "2026-01-02" : null, entity.GetString("Date"));
        Assert.Equal(kind is AgentScheduleKind.Once ? null : "2026-12-31", entity.GetString("EndDate"));
        Assert.Equal(kind is AgentScheduleKind.Weekly ? "Monday,Friday" : "", entity.GetString("DaysOfWeek"));
        Assert.Equal(task.NextRunAt.HasValue, entity.ContainsKey("NextRunAt"));
        Assert.Equal(task.NextRunAt?.ToUniversalTime(), entity.GetDateTimeOffset("NextRunAt"));

        var restored = TableAgentScheduledTaskStore.FromEntity(entity);

        Assert.Equal(schedule.DaysOfWeek.ToArray(), restored.Schedule.DaysOfWeek.ToArray());
        Assert.Equal(task, restored with { Schedule = restored.Schedule with { DaysOfWeek = schedule.DaysOfWeek } });
        Assert.Equal(task.NextRunAt.HasValue ? TimeSpan.Zero : (TimeSpan?)null, restored.NextRunAt?.Offset);
    }

    [Theory]
    [InlineData("Text", null, typeof(FormatException))]
    [InlineData("Kind", "Unknown", typeof(ArgumentException))]
    [InlineData("Time", "8:30", typeof(FormatException))]
    [InlineData("Time", "08:15", typeof(FormatException))]
    public static void FromEntity_InvalidRow_ExpectException(string property, string? value, Type exceptionType)
    {
        var entity = TableAgentScheduledTaskStore.ToEntity(CreateTask("task"));
        entity.ETag = new ETag("stored-version");
        if (value is null)
        {
            entity.Remove(property);
        }
        else
        {
            entity[property] = value;
        }

        Assert.Throws(exceptionType, () => { _ = TableAgentScheduledTaskStore.FromEntity(entity); });
    }

    [Theory]
    [InlineData("")]
    [InlineData("task/id")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public static async Task Mutations_InvalidRowKey_ExpectFalseWithoutStorage(string taskId)
    {
        // Any attempt to initialize or use the table fails because there is no client.
        var store = new TableAgentScheduledTaskStore(null!);
        var task = CreateTask(taskId) with { Version = "stored-version" };
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.False(await store.DeleteAsync(task.TelegramUserId, taskId, cancellationToken));
        Assert.False(await store.SetPausedAsync(task.TelegramUserId, taskId, true, null, cancellationToken));
        Assert.False(await store.TryClaimAsync(task, Now.AddDays(1), cancellationToken));
        Assert.False(await store.TryClaimAsync(task, null, cancellationToken));
        Assert.False(await store.UpdateAsync(task, cancellationToken));
    }

    [Fact]
    public static async Task Mutations_InvalidId_ExpectFalseInMemory()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var task = CreateTask("task-id") with { Version = "stored-version" };
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.False(await store.DeleteAsync(task.TelegramUserId, task.Id, cancellationToken));
        Assert.False(await store.SetPausedAsync(task.TelegramUserId, task.Id, true, null, cancellationToken));
        Assert.False(await store.TryClaimAsync(task, Now.AddDays(1), cancellationToken));
        Assert.False(await store.UpdateAsync(task, cancellationToken));
    }

    private static AgentScheduledTask CreateTask(string id, long userId = 1)
        =>
        new(id, userId, userId, "Synthetic task", new(AgentScheduleKind.Daily, new(12, 0), "UTC"), Now)
        {
            NextRunAt = Now
        };
}
