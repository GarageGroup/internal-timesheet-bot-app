using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduledTaskStoreTest
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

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

    private static AgentScheduledTask CreateTask(string id, long userId = 1)
        =>
        new(id, userId, userId, "Synthetic task", new(AgentScheduleKind.Daily, new(12, 0), "UTC"), Now)
        {
            NextRunAt = Now
        };
}
