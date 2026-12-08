using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduledTaskPluginTest
{
    private static readonly DateTimeOffset Now = new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Once", "2026-02-03", null, 0, 3)]
    [InlineData("Daily", null, null, 0, 1)]
    [InlineData("Weekly", null, "Monday", 0, 2)]
    [InlineData("Monthly", null, null, 31, 28)]
    public static async Task CreateAsync_ValidSchedule_ExpectStoredTask(
        string kind, string? date, string? weekday, int day, int expectedDay)
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var plugin = CreatePlugin(store);

        var result = await plugin.CreateAsync("  Send\n my agenda ", kind, "16:30", CancellationToken,
            date, weekday is null ? null : [weekday], day == 0 ? null : day, kind is "Once" ? null : "2026-02-28");

        var task = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.Equal("Send my agenda", task.Text);
        Assert.Equal(456, task.TelegramChatId);
        Assert.Equal("en", task.Locale);
        Assert.Equal(Now, task.CreatedAt);
        Assert.Equal("Europe/Moscow", task.Schedule.TimeZoneId);
        Assert.Equal(Enum.Parse<AgentScheduleKind>(kind), task.Schedule.Kind);
        Assert.Equal(new TimeOnly(16, 30), task.Schedule.Time);
        Assert.Equal(date is null ? (DateOnly?)null : new(2026, 2, 3), task.Schedule.Date);
        Assert.Equal(weekday is null ? Array.Empty<DayOfWeek>() : [DayOfWeek.Monday], task.Schedule.DaysOfWeek);
        Assert.Equal(day == 0 ? (int?)null : day, task.Schedule.DayOfMonth);
        Assert.Equal(kind is "Once" ? (DateOnly?)null : new(2026, 2, 28), task.Schedule.EndDate);
        Assert.Equal(new DateTimeOffset(2026, 2, expectedDay, 13, 30, 0, TimeSpan.Zero), task.NextRunAt);
        Assert.Contains("16:30 +03:00", result);

        using var list = JsonDocument.Parse(await plugin.ListAsync(CancellationToken));
        var entry = Assert.Single(list.RootElement.EnumerateArray());
        Assert.Equal(task.Id, entry.GetProperty("Id").GetString());
        Assert.Equal(TimeSpan.FromHours(3), entry.GetProperty("NextRunAt").GetDateTimeOffset().Offset);
        Assert.False(entry.GetProperty("IsPaused").GetBoolean());
    }

    [Fact]
    public static async Task CreateAsync_ExplicitTimeZone_ExpectStoredZoneAndLocalFirstRun()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var plugin = CreatePlugin(store);

        var result = await plugin.CreateAsync("Send my agenda", "Daily", "16:30", CancellationToken, timeZone: "Europe/Berlin");

        var task = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.Equal("Europe/Berlin", task.Schedule.TimeZoneId);
        Assert.Equal(Now.AddHours(3.5), task.NextRunAt);
        Assert.Contains("2026-02-01 16:30 +01:00 (Europe/Berlin)", result);
    }

    [Fact]
    public static async Task CreateAsync_UnknownTimeZone_ExpectError()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var plugin = CreatePlugin(store);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            plugin.CreateAsync("Send my agenda", "Daily", "16:30", CancellationToken, timeZone: "UnknownZone"));

        Assert.Contains("IANA time zone identifier", error.Message);
        Assert.Empty(await store.GetAsync(123, CancellationToken));
    }

    [Theory]
    [InlineData("Invalid", "16:30", null, null, null, null, "Kind must")]
    [InlineData("Daily", "4:30", null, null, null, null, "HH:mm")]
    [InlineData("Daily", "16:15", null, null, null, null, "half hour")]
    [InlineData("Once", "16:30", "invalid", null, null, null, "Date must")]
    [InlineData("Once", "16:30", null, null, null, null, "Date is required")]
    [InlineData("Weekly", "16:30", null, "1", null, null, "English day names")]
    [InlineData("Weekly", "16:30", null, null, null, null, "valid days")]
    [InlineData("Monthly", "16:30", null, null, 32, null, "between 1 and 31")]
    [InlineData("Daily", "16:30", null, null, null, "invalid", "EndDate must")]
    [InlineData("Daily", "16:30", null, null, null, "2026-01-31", "no future run")]
    [InlineData("Once", "16:30", "2026-01-31", null, null, null, "no future run")]
    public static async Task CreateAsync_InvalidSchedule_ExpectError(
        string kind, string time, string? date, string? weekday, int? day, string? endDate, string expected)
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var plugin = CreatePlugin(store);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            plugin.CreateAsync("Send my agenda", kind, time, CancellationToken, date, weekday is null ? null : [weekday], day, endDate));

        Assert.Contains(expected, error.Message);
        Assert.Empty(await store.GetAsync(123, CancellationToken));
    }

    [Theory]
    [InlineData(0, "empty")]
    [InlineData(501, "longer than 500")]
    public static async Task CreateAsync_InvalidText_ExpectError(int length, string expected)
    {
        var plugin = CreatePlugin(new InMemoryAgentScheduledTaskStore());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => plugin.CreateAsync(new string('x', length), "Daily", "16:30", CancellationToken));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public static async Task CreateAsync_ElevenConcurrentRequests_ExpectTenTasks()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var plugin = CreatePlugin(store);
        for (var index = 0; index < 9; index++)
        {
            _ = await plugin.CreateAsync("Send my agenda", "Daily", "16:30", CancellationToken);
        }

        var first = plugin.CreateAsync("Send my agenda", "Daily", "16:30", CancellationToken);
        var second = plugin.CreateAsync("Send my agenda", "Daily", "16:30", CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Task.WhenAll(first, second));

        Assert.Contains("10 scheduled tasks", error.Message);
        Assert.Equal(10, (await store.GetAsync(123, CancellationToken)).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task ResumeAsync_OwnPausedTask_ExpectNextRunOrDeletion(bool expired)
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var plugin = CreatePlugin(store);
        await store.AddAsync(new("task1", 123, 456, "Send my agenda", new(AgentScheduleKind.Daily, new(16, 30), "UTC")
        {
            EndDate = expired ? new DateOnly(2026, 1, 31) : null
        }, Now.AddDays(-2)) { IsPaused = true }, CancellationToken);

        var result = await plugin.ResumeAsync("task1", CancellationToken);
        var tasks = await store.GetAsync(123, CancellationToken);
        if (expired)
        {
            Assert.Contains("deleted", result);
            Assert.Empty(tasks);
        }
        else
        {
            var task = Assert.Single(tasks);
            Assert.False(task.IsPaused);
            Assert.Equal(Now.Date.AddHours(16.5), task.NextRunAt?.UtcDateTime);
            _ = await plugin.DeleteAsync(task.Id, CancellationToken);
            Assert.Empty(await store.GetAsync(123, CancellationToken));
        }
    }

    [Fact]
    public static async Task ManageAsync_AnotherUserOwnsTask_ExpectNoAccess()
    {
        var store = new InMemoryAgentScheduledTaskStore();
        var plugin = CreatePlugin(store);
        var other = CreatePlugin(store, 789);
        _ = await plugin.CreateAsync("Send my agenda", "Daily", "16:30", CancellationToken);
        var task = Assert.Single(await store.GetAsync(123, CancellationToken));

        Assert.Equal("[]", await other.ListAsync(CancellationToken));
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => other.DeleteAsync(task.Id, CancellationToken));
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => other.ResumeAsync(task.Id, CancellationToken));
        _ = Assert.Single(await store.GetAsync(123, CancellationToken));
    }

    private static AgentScheduledTaskPlugin CreatePlugin(IAgentScheduledTaskStore store, long userId = 123)
        =>
        new(store, userId, 456, "en", TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"), new FixedTime());

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
