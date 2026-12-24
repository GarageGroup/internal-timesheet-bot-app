using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduledRequestPluginTest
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
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);

        var result = await plugin.CreateAsync("  Send\n my agenda ", "16:30", CancellationToken,
            kind, date, weekday is null ? null : [weekday], day == 0 ? null : day, kind is "Once" ? null : "2026-02-28");

        var request = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.Equal("Send my agenda", request.Text);
        Assert.Equal(456, request.TelegramChatId);
        Assert.Equal("en", request.Locale);
        Assert.Equal(Now, request.CreatedAt);
        Assert.Equal("Europe/Moscow", request.Schedule.TimeZoneId);
        Assert.Equal(Enum.Parse<AgentScheduleKind>(kind), request.Schedule.Kind);
        Assert.Equal(new TimeOnly(16, 30), request.Schedule.Time);
        Assert.Equal(date is null ? (DateOnly?)null : new(2026, 2, 3), request.Schedule.Date);
        Assert.Equal(weekday is null ? Array.Empty<DayOfWeek>() : [DayOfWeek.Monday], request.Schedule.DaysOfWeek);
        Assert.Equal(day == 0 ? (int?)null : day, request.Schedule.DayOfMonth);
        Assert.Equal(kind is "Once" ? (DateOnly?)null : new(2026, 2, 28), request.Schedule.EndDate);
        Assert.Equal(new DateTimeOffset(2026, 2, expectedDay, 13, 30, 0, TimeSpan.Zero), request.NextRunAt);
        Assert.Contains("16:30 +03:00", result);

        using var list = JsonDocument.Parse(await plugin.ListAsync(CancellationToken));
        var entry = Assert.Single(list.RootElement.EnumerateArray());
        Assert.Equal(request.Id, entry.GetProperty("Id").GetString());
        Assert.Equal(TimeSpan.FromHours(3), entry.GetProperty("NextRunAt").GetDateTimeOffset().Offset);
        Assert.False(entry.GetProperty("IsPaused").GetBoolean());
    }

    [Fact]
    public static async Task CreateAsync_ExplicitTimeZone_ExpectStoredZoneAndLocalFirstRun()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);

        var result = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily", timeZone: "Europe/Berlin");

        var request = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.Equal("Europe/Berlin", request.Schedule.TimeZoneId);
        Assert.Equal(Now.AddHours(3.5), request.NextRunAt);
        Assert.Contains("2026-02-01 16:30 +01:00 (Europe/Berlin)", result);
    }

    [Fact]
    public static async Task CreateAsync_UnknownTimeZone_ExpectError()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily", timeZone: "UnknownZone"));

        Assert.Contains("IANA time zone identifier", error.Message);
        Assert.Empty(await store.GetAsync(123, CancellationToken));
    }

    [Theory]
    [InlineData("Invalid", "16:30", null, null, null, null, "Kind must")]
    [InlineData("Daily", "4:30", null, null, null, null, "HH:mm")]
    [InlineData("Daily", "16:15", null, null, null, null, "half hour")]
    [InlineData("Once", "16:30", "invalid", null, null, null, "Date must")]
    [InlineData("Weekly", "16:30", null, "1", null, null, "English day names")]
    [InlineData("Weekly", "16:30", null, null, null, null, "valid days")]
    [InlineData("Monthly", "16:30", null, null, 32, null, "between 1 and 31")]
    [InlineData("Daily", "16:30", null, null, null, "invalid", "EndDate must")]
    [InlineData("Daily", "16:30", null, null, null, "2026-01-31", "no future run")]
    [InlineData("Once", "16:30", "2026-01-31", null, null, null, "no future run")]
    public static async Task CreateAsync_InvalidSchedule_ExpectError(
        string kind, string time, string? date, string? weekday, int? day, string? endDate, string expected)
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            plugin.CreateAsync("Send my agenda", time, CancellationToken, kind, date, weekday is null ? null : [weekday], day, endDate));

        Assert.Contains(expected, error.Message);
        Assert.Empty(await store.GetAsync(123, CancellationToken));
    }

    [Fact]
    public static async Task CreateAsync_NoKindAndNoDate_ExpectOnceTaskToday()
    {
        var store = new InMemoryAgentScheduledRequestStore();

        var result = await CreatePlugin(store).CreateAsync("Send my agenda", "16:30", CancellationToken);

        var request = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.Equal(AgentScheduleKind.Once, request.Schedule.Kind);
        Assert.Equal(new DateOnly(2026, 2, 1), request.Schedule.Date);
        Assert.Equal(new DateTimeOffset(2026, 2, 1, 13, 30, 0, TimeSpan.Zero), request.NextRunAt);
        Assert.Contains("2026-02-01 16:30 +03:00", result);
    }

    [Fact]
    public static async Task CreateAsync_NoDateInTimeZoneWhereTomorrowHasCome_ExpectDateOfThatTimeZone()
    {
        var store = new InMemoryAgentScheduledRequestStore();

        // It is 12:00 UTC on the first of February and 01:00 on the second in Auckland
        _ = await CreatePlugin(store).CreateAsync("Send my agenda", "16:30", CancellationToken, timeZone: "Pacific/Auckland");

        Assert.Equal(new DateOnly(2026, 2, 2), Assert.Single(await store.GetAsync(123, CancellationToken)).Schedule.Date);
    }

    [Fact]
    public static async Task CreateAsync_NoDateAndTimeHasPassedToday_ExpectErrorWithLocalTime()
    {
        var store = new InMemoryAgentScheduledRequestStore();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreatePlugin(store).CreateAsync("Send my agenda", "14:30", CancellationToken));

        Assert.Contains("no future run", error.Message);
        Assert.Contains("It is 2026-02-01 15:00 now in Europe/Moscow", error.Message);
        Assert.Empty(await store.GetAsync(123, CancellationToken));
    }

    [Fact]
    public static async Task CreateAsync_OnceDateOfConfirmedCard_ExpectThatDate()
    {
        var store = new InMemoryAgentScheduledRequestStore();

        _ = await CreatePlugin(store).WithOnceDate(new(2026, 2, 2)).CreateAsync("Send my agenda", "14:30", CancellationToken);

        Assert.Equal(new DateOnly(2026, 2, 2), Assert.Single(await store.GetAsync(123, CancellationToken)).Schedule.Date);
    }

    [Fact]
    public static async Task GetPreviewAsync_NoKindAndNoDate_ExpectOnceToday()
    {
        var plugin = CreatePlugin(new InMemoryAgentScheduledRequestStore());

        var preview = await plugin.GetPreviewAsync(
            AgentScheduledRequestPlugin.CreateFunctionName, ReadArguments("""{"text":"Send my agenda","time":"16:30"}"""), CancellationToken);

        Assert.Contains(new AgentActionArgument("scheduleKind", "once"), preview);
        Assert.Contains(new AgentActionArgument("scheduleDate", "2026-02-01"), preview);
        Assert.Contains(new AgentActionArgument("scheduleZone", "Europe/Moscow"), preview);
    }

    [Theory]
    [InlineData("""{"text":"Send my agenda","time":"14:30"}""")]
    [InlineData("""{"text":"Send my agenda","time":"16:30","date":"2026-01-31"}""")]
    [InlineData("""{"text":"Send my agenda","time":"16:30","kind":"Daily","endDate":"2026-01-31"}""")]
    public static async Task GetPreviewAsync_ScheduleHasNoFutureRun_ExpectError(string arguments)
    {
        var plugin = CreatePlugin(new InMemoryAgentScheduledRequestStore());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await plugin.GetPreviewAsync(AgentScheduledRequestPlugin.CreateFunctionName, ReadArguments(arguments), CancellationToken));

        Assert.Contains("no future run", error.Message);
    }

    [Theory]
    [InlineData(0, "empty")]
    [InlineData(501, "longer than 500")]
    public static async Task CreateAsync_InvalidText_ExpectError(int length, string expected)
    {
        var plugin = CreatePlugin(new InMemoryAgentScheduledRequestStore());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => plugin.CreateAsync(new string('x', length), "16:30", CancellationToken, "Daily"));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public static async Task CreateAsync_CustomLimits_ExpectLengthAndCountEnforcedAfterZoneChange()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = new AgentScheduledRequestPlugin(store, 123, 456, "en", TimeZoneInfo.Utc, new FixedTime(), maxLength: 4, maxCount: 1)
            .WithTimeZone(TimeZoneInfo.Utc);

        _ = await plugin.CreateAsync("1234", "16:30", CancellationToken, "Daily");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));
        var lengthError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => plugin.UpdateAsync(request.Id, CancellationToken, text: "12345"));
        var countError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => plugin.CreateAsync("1234", "17:30", CancellationToken, "Daily"));

        Assert.Contains("longer than 4", lengthError.Message);
        Assert.Contains("limit is 1", countError.Message);
        Assert.Equal("1234", Assert.Single(await store.GetAsync(123, CancellationToken)).Text);
    }

    [Fact]
    public static async Task CreateAsync_ElevenConcurrentRequests_ExpectTenTasks()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        for (var index = 0; index < 9; index++)
        {
            _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily");
        }

        var first = plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily");
        var second = plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Task.WhenAll(first, second));

        Assert.Contains("10 scheduled requests", error.Message);
        Assert.Equal(10, (await store.GetAsync(123, CancellationToken)).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task ResumeAsync_OwnPausedTask_ExpectNextRunOrDeletion(bool expired)
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        await store.AddAsync(new("request1", 123, 456, "Send my agenda", new(AgentScheduleKind.Daily, new(16, 30), "UTC")
        {
            EndDate = expired ? new DateOnly(2026, 1, 31) : null
        }, Now.AddDays(-2)) { IsPaused = true }, CancellationToken);

        var result = await plugin.ResumeAsync("request1", CancellationToken);
        var requests = await store.GetAsync(123, CancellationToken);
        if (expired)
        {
            Assert.Contains("deleted", result);
            Assert.Empty(requests);
        }
        else
        {
            var request = Assert.Single(requests);
            Assert.False(request.IsPaused);
            Assert.Equal(Now.Date.AddHours(16.5), request.NextRunAt?.UtcDateTime);
            _ = await plugin.DeleteAsync(request.Id, CancellationToken);
            Assert.Empty(await store.GetAsync(123, CancellationToken));
        }
    }

    [Fact]
    public static async Task UpdateAsync_TimeOnly_ExpectOtherValuesKeptAndNextRunMoved()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Weekly", daysOfWeek: ["Monday"], endDate: "2026-02-28");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));

        var result = await plugin.UpdateAsync(request.Id, CancellationToken, time: "18:00");

        var updated = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.Equal(request.Id, updated.Id);
        Assert.Equal(request.Text, updated.Text);
        Assert.Equal(request.Schedule with { Time = new(18, 0) }, updated.Schedule with { DaysOfWeek = request.Schedule.DaysOfWeek });
        Assert.Equal([DayOfWeek.Monday], updated.Schedule.DaysOfWeek);
        Assert.Equal(new DateTimeOffset(2026, 2, 2, 15, 0, 0, TimeSpan.Zero), updated.NextRunAt);
        Assert.Contains("2026-02-02 18:00 +03:00 (Europe/Moscow)", result);
    }

    [Fact]
    public static async Task UpdateAsync_TextAndTimeZone_ExpectScheduleInNewTimeZone()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));

        _ = await plugin.UpdateAsync(request.Id, CancellationToken, text: "  Send my\n meetings ", timeZone: "Europe/Berlin");

        var updated = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.Equal("Send my meetings", updated.Text);
        Assert.Equal("Europe/Berlin", updated.Schedule.TimeZoneId);
        Assert.Equal(new DateTimeOffset(2026, 2, 1, 15, 30, 0, TimeSpan.Zero), updated.NextRunAt);
    }

    [Fact]
    public static async Task UpdateAsync_OnceBecomesWeekly_ExpectDateDropped()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, date: "2026-02-03");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));

        _ = await plugin.UpdateAsync(request.Id, CancellationToken, kind: "Weekly", daysOfWeek: ["Friday"]);

        var schedule = Assert.Single(await store.GetAsync(123, CancellationToken)).Schedule;
        Assert.Equal(AgentScheduleKind.Weekly, schedule.Kind);
        Assert.Null(schedule.Date);
        Assert.Equal([DayOfWeek.Friday], schedule.DaysOfWeek);
        Assert.Equal(new TimeOnly(16, 30), schedule.Time);
    }

    [Fact]
    public static async Task UpdateAsync_WeeklyBecomesOnce_ExpectTodayAndRepeatValuesDropped()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Weekly", daysOfWeek: ["Monday"], endDate: "2026-02-28");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));

        _ = await plugin.UpdateAsync(request.Id, CancellationToken, kind: "Once");

        var schedule = Assert.Single(await store.GetAsync(123, CancellationToken)).Schedule;
        Assert.Equal(AgentScheduleKind.Once, schedule.Kind);
        Assert.Equal(new DateOnly(2026, 2, 1), schedule.Date);
        Assert.Empty(schedule.DaysOfWeek);
        Assert.Null(schedule.EndDate);
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("2026-03-31", "2026-03-31")]
    [InlineData(null, "2026-02-28")]
    public static async Task UpdateAsync_EndDate_ExpectRemovedReplacedOrKept(string? endDate, string? expected)
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily", endDate: "2026-02-28");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));

        _ = await plugin.UpdateAsync(request.Id, CancellationToken, time: "17:00", endDate: endDate);

        Assert.Equal(
            expected is null ? (DateOnly?)null : DateOnly.ParseExact(expected, "yyyy-MM-dd"),
            Assert.Single(await store.GetAsync(123, CancellationToken)).Schedule.EndDate);
    }

    [Fact]
    public static async Task UpdateAsync_PausedTask_ExpectStillPausedWithoutNextRun()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.True(await store.SetPausedAsync(123, request.Id, true, null, CancellationToken));

        var result = await plugin.UpdateAsync(request.Id, CancellationToken, time: "18:00");

        var updated = Assert.Single(await store.GetAsync(123, CancellationToken));
        Assert.True(updated.IsPaused);
        Assert.Null(updated.NextRunAt);
        Assert.Equal(new TimeOnly(18, 0), updated.Schedule.Time);
        Assert.Contains("paused", result);
    }

    [Theory]
    [InlineData(null, "16:30", null, "already has these values")]
    [InlineData("Send my agenda", null, null, "already has these values")]
    [InlineData(null, "16:15", null, "half hour")]
    [InlineData(null, null, "2026-01-31", "no future run")]
    [InlineData("", null, null, "empty")]
    public static async Task UpdateAsync_InvalidChange_ExpectErrorAndTaskUnchanged(string? text, string? time, string? date, string expected)
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, date: "2026-02-03");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => plugin.UpdateAsync(request.Id, CancellationToken, text, time: time, date: date));

        Assert.Contains(expected, error.Message);
        Assert.Equal(request, Assert.Single(await store.GetAsync(123, CancellationToken)));
    }

    [Fact]
    public static async Task GetPreviewAsync_Update_ExpectOldValuesInReferenceAndAllNewValues()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, date: "2026-02-03");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));

        var preview = await plugin.GetPreviewAsync(
            AgentScheduledRequestPlugin.UpdateFunctionName,
            ReadArguments($$"""{"requestId":"{{request.Id}}","time":"18:00","kind":"Daily"}"""),
            CancellationToken);

        Assert.Equal("requestId", preview[0].Name);
        Assert.Equal(request.Id, preview[0].Value);
        Assert.Equal(
            [new("requestText", "Send my agenda"), new("scheduleKind", "once"), new("scheduleTime", "16:30"),
                new("scheduleZone", "Europe/Moscow"), new("scheduleDate", "2026-02-03")],
            Assert.IsType<AgentActionArgument[]>(preview[0].Details));
        Assert.Equal(
            [new("requestText", "Send my agenda"), new("scheduleKind", "daily"), new("scheduleTime", "18:00"), new("scheduleZone", "Europe/Moscow")],
            preview[1..]);
        Assert.Equal(request, Assert.Single(await store.GetAsync(123, CancellationToken)));
    }

    [Fact]
    public static async Task ManageAsync_AnotherUserOwnsTask_ExpectNoAccess()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var plugin = CreatePlugin(store);
        var other = CreatePlugin(store, 789);
        _ = await plugin.CreateAsync("Send my agenda", "16:30", CancellationToken, "Daily");
        var request = Assert.Single(await store.GetAsync(123, CancellationToken));

        Assert.Equal("[]", await other.ListAsync(CancellationToken));
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => other.DeleteAsync(request.Id, CancellationToken));
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => other.ResumeAsync(request.Id, CancellationToken));
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => other.UpdateAsync(request.Id, CancellationToken, time: "18:00"));
        _ = Assert.Single(await store.GetAsync(123, CancellationToken));
    }

    private static AgentScheduledRequestPlugin CreatePlugin(IAgentScheduledRequestStore store, long userId = 123)
        =>
        new(store, userId, 456, "en", TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"), new FixedTime());

    private static Dictionary<string, JsonElement> ReadArguments(string json)
        =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
