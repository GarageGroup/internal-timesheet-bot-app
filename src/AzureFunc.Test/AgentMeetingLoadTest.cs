using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

// A change of a meeting the bot does not know is shown with the values the bot reads from the calendar itself
public static class AgentMeetingLoadTest
{
    private static readonly string MeetingId = "AAMkAGI2TG93AAA=" + new string('m', 120);

    private static readonly string MeetingJson =
        $$$"""{"id":"{{{MeetingId}}}","name":"Daily (2026-12-04 11:00)","subject":"Daily","start":"2026-12-04T11:00:00+02:00","end":"2026-12-04T11:30:00+02:00","original":{"timeZone":"Europe/Moscow"},"series":{"repeat":"weekly","interval":1,"daysOfWeek":["Friday"],"startDate":"2026-12-04","endDate":"2027-12-31"}}""";

    [Fact]
    public static async Task Filter_UpdateOfUnknownMeeting_ExpectMeetingReadAndOldValuesInArguments()
    {
        var calls = new List<string?>();
        var (filter, context) = Create(calls, MeetingJson, "Calendar.get_meeting");

        await filter.OnAutoFunctionInvocationAsync(context, static _ => Task.CompletedTask);

        Assert.Equal([MeetingId], calls);

        var meeting = Assert.Single(Assert.Single(filter.CapturedCalls).Arguments, static argument => argument.Name is "meetingId");
        Assert.Equal("Daily (2026-12-04 11:00)", meeting.Display);
        Assert.Equal(
            ["subject", "start", "end", "originalTimeZone", "repeat", "repeatDays", "repeatInterval", "repeatUntil"],
            (meeting.Details ?? []).Select(static detail => detail.Name));
    }

    [Fact]
    public static async Task Filter_GetMeetingRequiresConfirmation_ExpectMeetingNotRead()
    {
        var calls = new List<string?>();
        var (filter, context) = Create(calls, MeetingJson);

        await filter.OnAutoFunctionInvocationAsync(context, static _ => Task.CompletedTask);

        Assert.Empty(calls);
        Assert.Single(filter.CapturedCalls);
    }

    [Fact]
    public static async Task Filter_GetMeetingFails_ExpectChangeStillPrepared()
    {
        var calls = new List<string?>();
        var (filter, context) = Create(calls, null, "Calendar.get_meeting");

        await filter.OnAutoFunctionInvocationAsync(context, static _ => Task.CompletedTask);

        Assert.Equal([MeetingId], calls);
        var meeting = Assert.Single(Assert.Single(filter.CapturedCalls).Arguments, static argument => argument.Name is "meetingId");
        Assert.Null(meeting.Details);
    }

    private static (AgentToolInvocationFilter Filter, AutoFunctionInvocationContext Context) Create(
        List<string?> calls, string? meetingJson, params string[] noConfirmationFunctions)
    {
        var getMeeting = KernelFunctionFactory.CreateFromMethod(
            (string meetingId, string? meetingStart) =>
            {
                calls.Add(meetingId);
                return meetingJson ?? throw new InvalidOperationException("The meeting is not found");
            },
            "get_meeting");

        var updateMeeting = KernelFunctionFactory.CreateFromMethod(
            static (string meetingId, string? startTime) => "updated",
            "update_meeting");

        var kernel = new Kernel();
        kernel.Plugins.Add(KernelPluginFactory.CreateFromFunctions("Calendar", [getMeeting, updateMeeting]));

        var filter = new AgentToolInvocationFilter(
            new HashSet<string>(noConfirmationFunctions, StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new AgentEntityCache(),
            15,
            NullLogger.Instance);

        var function = kernel.Plugins.GetFunction("Calendar", "update_meeting");
        var context = new AutoFunctionInvocationContext(
            kernel, function, new FunctionResult(function), new ChatHistory(), new(AuthorRole.Assistant, string.Empty))
        {
            Arguments = new() { ["meetingId"] = MeetingId, ["startTime"] = "12:05", ["meetingStart"] = "2026-12-04T11:00" },
            FunctionCount = 1
        };

        return (filter, context);
    }
}
