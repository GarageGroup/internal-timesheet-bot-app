using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduledTaskDispatcherTest
{
    private static readonly DateTimeOffset Due = DateTimeOffset.UnixEpoch.AddDays(1);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public static async Task RunDueAsync_DueTask_ExpectClaimBeforeExecution(bool once, bool endsToday)
    {
        var kind = once ? AgentScheduleKind.Once : AgentScheduleKind.Daily;
        var store = new InMemoryAgentScheduledTaskStore();
        var task = CreateTask("task") with
        {
            Schedule = new(kind, new(0, 0), "UTC")
            {
                Date = kind is AgentScheduleKind.Once ? DateOnly.FromDateTime(Due.UtcDateTime) : null,
                EndDate = endsToday ? DateOnly.FromDateTime(Due.UtcDateTime) : null
            }
        };
        await store.AddAsync(task, TestContext.Current.CancellationToken);

        var runner = new FakeRunner(async _ =>
        {
            var remaining = await store.GetAsync(task.TelegramUserId, TestContext.Current.CancellationToken);
            if (kind is AgentScheduleKind.Once || endsToday)
            {
                Assert.Empty(remaining);
            }
            else
            {
                Assert.Equal(Due.AddDays(1), Assert.Single(remaining).NextRunAt);
            }

            return AgentScheduledTaskRunStatus.Sent;
        });
        var dispatcher = CreateDispatcher(store, runner, Due);

        Assert.Equal(new AgentScheduledTaskDispatchResult(1, 0, 0, 0), await dispatcher.RunDueAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new AgentScheduledTaskDispatchResult(0, 0, 0, 0), await dispatcher.RunDueAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new[] { task.Id }, runner.Calls);
    }

    [Theory]
    [InlineData(59, 1, 0)]
    [InlineData(60, 1, 0)]
    [InlineData(61, 0, 1)]
    public static async Task RunDueAsync_VaryingLateness_ExpectRunOrSkip(int minutesLate, int run, int skipped)
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var task = CreateTask("due");
        var future = CreateTask("future") with { NextRunAt = Due.AddDays(1) };
        var paused = CreateTask("paused") with { IsPaused = true };
        await store.AddAsync(task, TestContext.Current.CancellationToken);
        await store.AddAsync(future, TestContext.Current.CancellationToken);
        await store.AddAsync(paused, TestContext.Current.CancellationToken);
        var before = await store.GetAsync(task.TelegramUserId, TestContext.Current.CancellationToken);
        var runner = new FakeRunner(static _ => new(AgentScheduledTaskRunStatus.NothingToSend));

        var result = await CreateDispatcher(store, runner, Due.AddMinutes(minutesLate)).RunDueAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new AgentScheduledTaskDispatchResult(run, skipped, 0, 0), result);
        Assert.Equal(run, runner.Calls.Count);
        var after = await store.GetAsync(task.TelegramUserId, TestContext.Current.CancellationToken);
        Assert.Equal(Due.AddDays(1), after[0].NextRunAt);
        Assert.Equal(before[1], after[1]);
        Assert.Equal(before[2], after[2]);
    }

    [Fact]
    public static async Task RunDueAsync_ClaimRaceAndRunnerFailures_ExpectRemainingTasksHandled()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        foreach (var id in new[] { "sent", "lost", "signin", "failed", "exception" })
        {
            await store.AddAsync(CreateTask(id), TestContext.Current.CancellationToken);
        }

        var runner = new FakeRunner(async task =>
        {
            if (task.Id == "exception")
            {
                // Change the version after the dispatcher reads the batch.
                Assert.True(await store.SetPausedAsync(task.TelegramUserId, "lost", true, null, TestContext.Current.CancellationToken));
                throw new InvalidOperationException("Synthetic runner failure");
            }

            return task.Id switch
            {
                "failed" => AgentScheduledTaskRunStatus.Failed,
                "signin" => AgentScheduledTaskRunStatus.SignInRequired,
                _ => AgentScheduledTaskRunStatus.Sent
            };
        });

        Assert.Equal(new AgentScheduledTaskDispatchResult(1, 0, 1, 3),
            await CreateDispatcher(store, runner, Due).RunDueAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new[] { "exception", "failed", "sent", "signin" }, runner.Calls);
    }

    [Fact]
    public static async Task RunDueAsync_MoreThanFiftyTasks_ExpectOnlyEarliestFiftyHandled()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        for (var user = 1; user <= 51; user++)
        {
            await store.AddAsync(CreateTask("early", user) with { NextRunAt = Due.AddMinutes(-30) }, TestContext.Current.CancellationToken);
        }

        await store.AddAsync(CreateTask("later"), TestContext.Current.CancellationToken);
        var runner = new FakeRunner(static _ => new(AgentScheduledTaskRunStatus.Sent));
        var dispatcher = CreateDispatcher(store, runner, Due);

        Assert.Equal(new AgentScheduledTaskDispatchResult(50, 0, 0, 0), await dispatcher.RunDueAsync(TestContext.Current.CancellationToken));
        Assert.All(runner.Calls, static id => Assert.Equal("early", id));
        Assert.Equal(2, (await store.GetDueAsync(Due, 50, TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public static async Task RunDueAsync_Disabled_ExpectNoDependenciesResolved()
    {
        using var provider = new ServiceCollection()
            .RegisterAgent()
            .AddSingleton(new AgentOption
            {
                Foundry = new(new("https://example.invalid"), "synthetic", "synthetic"),
                Message = new(TimeZoneInfo.Utc, 100, 10),
                Storage = new(string.Empty, "SyntheticHistory"),
                ScheduleEnabled = false
            })
            .AddSingleton<IAgentScheduledTaskStore>(static _ => throw new InvalidOperationException("Store resolved"))
            .AddScoped<IAgentScheduledTaskRunner>(static _ => throw new InvalidOperationException("Runner resolved"))
            .AddScoped<IAgentScheduledTaskSender>(static _ => throw new InvalidOperationException("Sender resolved"))
            .BuildServiceProvider();
        using var scope = provider.CreateScope();

        var dispatcher = scope.ServiceProvider.GetRequiredService<IAgentScheduledTaskDispatcher>();

        Assert.Equal(new AgentScheduledTaskDispatchResult(0, 0, 0, 0), await dispatcher.RunDueAsync(TestContext.Current.CancellationToken));
    }

    private static AgentScheduledTask CreateTask(string id, long userId = 1)
        =>
        new(id, userId, userId, "Read report", new(AgentScheduleKind.Daily, new(0, 0), "UTC"), DateTimeOffset.UnixEpoch)
        {
            NextRunAt = Due
        };

    private static AgentScheduledTaskDispatcher CreateDispatcher(
        IAgentScheduledTaskStore store, FakeRunner runner, DateTimeOffset now)
        =>
        new(store, runner, new FixedTimeProvider(now), NullLogger.Instance);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeRunner(Func<AgentScheduledTask, ValueTask<AgentScheduledTaskRunStatus>> run) : IAgentScheduledTaskRunner
    {
        public List<string> Calls { get; } = [];

        public ValueTask<AgentScheduledTaskRunStatus> RunAsync(AgentScheduledTask task, CancellationToken cancellationToken)
        {
            Calls.Add(task.Id);
            return run(task);
        }
    }
}
