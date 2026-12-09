using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

// A meeting is shown for confirmation with the free or busy status of its people, which the bot reads from the calendar itself
public static class AgentMeetingScheduleTest
{
    private static readonly string MeetingId = "AAMkAGI2TG93AAA=" + new string('s', 120);

    private static readonly string MeetingJson =
        $$$"""{"id":"{{{MeetingId}}}","name":"Sync (2026-12-14 11:00)","subject":"Sync","start":"2026-12-14T11:00:00+03:00","end":"2026-12-14T11:45:00+03:00","attendees":[{"name":"Anna Test","email":"anna@example.com","isUser":false},{"name":"Me Myself","email":"user@example.com","isUser":true},{"name":"Ivan Test","email":"ivan@example.com","isUser":false}]}""";

    private const string ScheduleJson =
        """{"timeZone":"Europe/Moscow","people":[{"email":"anna@example.com","isUser":false,"status":"free","items":[]},{"email":"ivan@example.com","isUser":false,"status":"busy","items":[]},{"email":"user@example.com","isUser":true,"status":"tentative","items":[]},{"email":"guest@other.example","isUser":false,"status":"unknown","items":[],"error":"The schedule of this person is not available."}],"freeSlots":[]}""";

    [Fact]
    public static void ForCreate_MeetingWithAttendees_ExpectAttendeesAtMeetingTime()
    {
        var actual = AgentMeetingSchedule.ForCreate(
            Arguments(new()
            {
                ["subject"] = "Sync",
                ["start"] = "2026-12-14T15:00",
                ["end"] = "2026-12-14T15:30",
                ["timeZone"] = "Europe/Berlin",
                ["attendees"] = new[] { "anna@example.com", "me" }
            }));

        Assert.NotNull(actual);
        Assert.Equal(["anna@example.com", "me"], actual.People);
        Assert.Equal("2026-12-14T15:00", actual.From);
        Assert.Equal("2026-12-14T15:30", actual.To);
        Assert.Equal("Europe/Berlin", actual.TimeZone);
        Assert.Empty(actual.Existing);
    }

    [Fact]
    public static void ForCreate_MeetingWithoutAttendees_ExpectNoRequest()
        =>
        Assert.Null(AgentMeetingSchedule.ForCreate(Arguments(new() { ["subject"] = "Focus", ["start"] = "2026-12-14T15:00", ["end"] = "2026-12-14T15:30" })));

    [Fact]
    public static void ForUpdate_NewStartWithoutEnd_ExpectAllOtherAttendeesAtNewTimeWithOldDuration()
    {
        var actual = AgentMeetingSchedule.ForUpdate(
            Arguments(new() { ["meetingId"] = MeetingId, ["start"] = "2026-12-15T16:00", ["addAttendees"] = new[] { "kira@example.com" } }), MeetingJson);

        Assert.NotNull(actual);
        Assert.Equal(["anna@example.com", "ivan@example.com", "kira@example.com"], actual.People);
        Assert.Equal(["anna@example.com", "ivan@example.com"], actual.Existing);
        Assert.Equal("2026-12-15T16:00", actual.From);
        Assert.Equal("2026-12-15T16:45:00", actual.To);
    }

    [Fact]
    public static void ForUpdate_NewTimeAndRemovedAttendee_ExpectRemovedAttendeeNotAsked()
    {
        var actual = AgentMeetingSchedule.ForUpdate(
            Arguments(new()
            {
                ["meetingId"] = MeetingId,
                ["start"] = "2026-12-15T16:00:00+03:00",
                ["end"] = "2026-12-15T17:00:00+03:00",
                ["removeAttendees"] = new[] { "IVAN@example.com" }
            }),
            MeetingJson);

        Assert.NotNull(actual);
        Assert.Equal(["anna@example.com"], actual.People);
        Assert.Equal("2026-12-15T17:00:00+03:00", actual.To);
    }

    [Fact]
    public static void ForUpdate_OnlyInvitedPeople_ExpectInvitedPeopleAtMeetingTime()
    {
        var actual = AgentMeetingSchedule.ForUpdate(
            Arguments(new() { ["meetingId"] = MeetingId, ["addAttendees"] = new[] { "kira@example.com" } }), MeetingJson);

        Assert.NotNull(actual);
        Assert.Equal(["kira@example.com"], actual.People);
        Assert.Empty(actual.Existing);
        Assert.Equal("2026-12-14T11:00:00+03:00", actual.From);
        Assert.Equal("2026-12-14T11:45:00+03:00", actual.To);
    }

    [Theory]
    [InlineData("""{"meetingId":"m","subject":"New title"}""")]
    [InlineData("""{"meetingId":"m","scope":"series","startTime":"12:00","addAttendees":["kira@example.com"]}""")]
    public static void ForUpdate_NothingToCheck_ExpectNoRequest(string argumentsJson)
    {
        var arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(argumentsJson)!;

        Assert.Null(AgentMeetingSchedule.ForUpdate(arguments, MeetingJson));
    }

    [Fact]
    public static void ForUpdate_NewStartOfUnknownMeeting_ExpectNoRequest()
        =>
        Assert.Null(AgentMeetingSchedule.ForUpdate(Arguments(new() { ["meetingId"] = MeetingId, ["start"] = "2026-12-15T16:00" }), meetingJson: null));

    [Theory]
    [InlineData("2026-12-15T16:00", "2026-12-15T16:45:00")]
    [InlineData("2026-12-15T23:30:00+02:00", "2026-12-16T00:15:00+02:00")]
    [InlineData("2026-12-15T16:00:00Z", "2026-12-15T16:45:00+00:00")]
    public static void AddDuration_ExpectEndWrittenLikeStart(string newStart, string expected)
        =>
        Assert.Equal(expected, AgentMeetingSchedule.AddDuration(newStart, "2026-12-14T11:00:00+03:00", "2026-12-14T11:45:00+03:00"));

    [Fact]
    public static void ReadStatuses_JsonInsideTextOfResult_ExpectStatuses()
    {
        var wrapped = JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = ScheduleJson } } });

        var actual = AgentMeetingSchedule.ReadStatuses(wrapped);

        Assert.Equal(4, actual.Length);
        Assert.Equal("busy", AgentMeetingSchedule.FindStatus(actual, "Ivan@example.com"));
        Assert.Equal("tentative", AgentMeetingSchedule.FindStatus(actual, "me"));
        Assert.Null(AgentMeetingSchedule.FindStatus(actual, "nobody@example.com"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"meetings":[]}""")]
    public static void ReadStatuses_NoSchedule_ExpectEmpty(string? json)
        =>
        Assert.Empty(AgentMeetingSchedule.ReadStatuses(json));

    [Theory]
    [InlineData("Anna Test 🟢", "Anna Test", " 🟢")]
    [InlineData("me 🔴", "me", " 🔴")]
    [InlineData("Anna Test", "Anna Test", "")]
    public static void IconSplit_ExpectNameAndIcon(string item, string expectedText, string expectedIcon)
        =>
        Assert.Equal((expectedText, expectedIcon), AgentScheduleIcon.Split(item));

    [Fact]
    public static async Task Filter_CreateMeetingWithAttendees_ExpectStatusIconsAfterNames()
    {
        var context = new FilterContext(ScheduleJson, "Calendar.get_schedule");
        context.Cache.Remember(15, """[{"name":"Anna Test","email":"anna@example.com"}]""");

        var call = await context.CaptureAsync(
            "create_meeting",
            new()
            {
                ["subject"] = "Sync",
                ["start"] = "2026-12-14T15:00",
                ["end"] = "2026-12-14T15:30",
                ["attendees"] = JsonSerializer.SerializeToElement(new[] { "anna@example.com", "ivan@example.com", "me", "guest@other.example" })
            });

        var request = Assert.Single(context.ScheduleCalls);
        Assert.Equal(["anna@example.com", "ivan@example.com", "me", "guest@other.example"], request.People);
        Assert.Equal(("2026-12-14T15:00", "2026-12-14T15:30"), (request.From, request.To));

        var attendees = Assert.Single(call.Arguments, static argument => argument.Name is "attendees");
        Assert.Equal("anna@example.com, ivan@example.com, me, guest@other.example", attendees.Value);
        Assert.Equal("Anna Test 🟢, ivan@example.com 🔴, me 🟡, guest@other.example ⚪", attendees.Display);

        // The call that is executed after the confirmation has only the arguments of the model
        Assert.DoesNotContain("🟢", call.ArgumentsJson, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task Filter_MeetingMovedToNewTime_ExpectRowOfAttendeesWithStatuses()
    {
        var context = new FilterContext(ScheduleJson, "Calendar.get_schedule", "Calendar.get_meeting");

        var call = await context.CaptureAsync("update_meeting", new() { ["meetingId"] = MeetingId, ["start"] = "2026-12-15T16:00" });

        var request = Assert.Single(context.ScheduleCalls);
        Assert.Equal(["anna@example.com", "ivan@example.com"], request.People);
        Assert.Equal(("2026-12-15T16:00", "2026-12-15T16:45:00"), (request.From, request.To));

        var attendees = Assert.Single(call.Arguments, static argument => argument.Name is "attendees");
        Assert.Equal("Anna Test 🟢, Ivan Test 🔴", attendees.Display);
        Assert.DoesNotContain("attendees", call.ArgumentsJson, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task Filter_PeopleInvitedToMeeting_ExpectStatusIconsOfInvitedPeople()
    {
        var context = new FilterContext(ScheduleJson, "Calendar.get_schedule", "Calendar.get_meeting");

        var call = await context.CaptureAsync(
            "update_meeting",
            new() { ["meetingId"] = MeetingId, ["addAttendees"] = JsonSerializer.SerializeToElement(new[] { "ivan@example.com" }) });

        var request = Assert.Single(context.ScheduleCalls);
        Assert.Equal(("2026-12-14T11:00:00+03:00", "2026-12-14T11:45:00+03:00"), (request.From, request.To));

        Assert.Equal("Ivan Test 🔴", Assert.Single(call.Arguments, static argument => argument.Name is "addAttendees").Display);
        Assert.DoesNotContain(call.Arguments, static argument => argument.Name is "attendees");
    }

    [Fact]
    public static async Task Filter_GetScheduleRequiresConfirmation_ExpectScheduleNotReadAndMeetingPrepared()
    {
        var context = new FilterContext(ScheduleJson);

        var call = await context.CaptureAsync(
            "create_meeting",
            new()
            {
                ["subject"] = "Sync",
                ["start"] = "2026-12-14T15:00",
                ["end"] = "2026-12-14T15:30",
                ["attendees"] = JsonSerializer.SerializeToElement(new[] { "anna@example.com" })
            });

        Assert.Empty(context.ScheduleCalls);
        Assert.Null(Assert.Single(call.Arguments, static argument => argument.Name is "attendees").Display);
    }

    [Fact]
    public static async Task Filter_GetScheduleFails_ExpectMeetingPreparedWithoutStatuses()
    {
        var context = new FilterContext(scheduleJson: null, "Calendar.get_schedule");

        var call = await context.CaptureAsync(
            "create_meeting",
            new()
            {
                ["subject"] = "Sync",
                ["start"] = "2026-12-14T15:00",
                ["end"] = "2026-12-14T15:30",
                ["attendees"] = JsonSerializer.SerializeToElement(new[] { "anna@example.com" })
            });

        Assert.Single(context.ScheduleCalls);
        Assert.Null(Assert.Single(call.Arguments, static argument => argument.Name is "attendees").Display);
    }

    private static Dictionary<string, JsonElement> Arguments(Dictionary<string, object> values)
        =>
        values.ToDictionary(static pair => pair.Key, static pair => JsonSerializer.SerializeToElement(pair.Value, pair.Value.GetType()));

    private sealed record class ScheduleCall(string[] People, string From, string To);

    private sealed class FilterContext
    {
        private readonly Kernel kernel = new();

        private readonly AgentToolInvocationFilter filter;

        public AgentEntityCache Cache { get; } = new();

        public List<ScheduleCall> ScheduleCalls { get; } = [];

        public FilterContext(string? scheduleJson, params string[] noConfirmationFunctions)
        {
            var getSchedule = KernelFunctionFactory.CreateFromMethod(
                (JsonElement people, string from, string to) =>
                {
                    ScheduleCalls.Add(new([.. people.EnumerateArray().Select(static item => item.GetString()!)], from, to));
                    return scheduleJson ?? throw new InvalidOperationException("The schedule is not available");
                },
                "get_schedule");

            var getMeeting = KernelFunctionFactory.CreateFromMethod(static (string meetingId) => MeetingJson, "get_meeting");

            var createMeeting = KernelFunctionFactory.CreateFromMethod(
                static (string subject, string start, string end, JsonElement? attendees) => "created", "create_meeting");

            var updateMeeting = KernelFunctionFactory.CreateFromMethod(
                static (string meetingId, string? start, JsonElement? addAttendees) => "updated", "update_meeting");

            kernel.Plugins.Add(KernelPluginFactory.CreateFromFunctions("Calendar", [getSchedule, getMeeting, createMeeting, updateMeeting]));

            filter = new(
                new HashSet<string>(noConfirmationFunctions, StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                Cache,
                15,
                NullLogger.Instance);
        }

        public async Task<AgentActionCall> CaptureAsync(string functionName, KernelArguments arguments)
        {
            var function = kernel.Plugins.GetFunction("Calendar", functionName);
            var context = new AutoFunctionInvocationContext(
                kernel, function, new FunctionResult(function), new ChatHistory(), new(AuthorRole.Assistant, string.Empty))
            {
                Arguments = arguments,
                FunctionCount = 1
            };

            await filter.OnAutoFunctionInvocationAsync(context, static _ => Task.CompletedTask);
            return Assert.Single(filter.CapturedCalls);
        }
    }
}
