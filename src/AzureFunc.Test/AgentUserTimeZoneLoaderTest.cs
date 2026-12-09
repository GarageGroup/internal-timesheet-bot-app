using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

// A scheduled request of a user the bot has never read the calendar for gets the time zone the bot reads from the calendar itself
public static class AgentUserTimeZoneLoaderTest
{
    private const long UserId = 15;

    private const string MeetingsJson = """{"timeZone":"Asia/Jerusalem","meetings":[]}""";

    private static readonly DateTimeOffset Now = new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public static async Task FindAsync_TimeZoneIsNotKnown_ExpectCalendarReadOnceForOneDay()
    {
        var calls = new List<(string From, string To)>();
        var cache = new AgentEntityCache();
        var kernel = CreateKernel(calls, MeetingsJson);

        var first = await FindAsync(kernel, cache, "Calendar.list_meetings");
        var second = await FindAsync(kernel, cache, "Calendar.list_meetings");

        Assert.Equal("Asia/Jerusalem", first?.Id);
        Assert.Equal("Asia/Jerusalem", second?.Id);
        Assert.Equal([("2026-02-01T00:00:00", "2026-02-02T00:00:00")], calls);
    }

    [Fact]
    public static async Task FindAsync_TimeZoneIsKnown_ExpectCalendarNotRead()
    {
        var calls = new List<(string From, string To)>();
        var cache = new AgentEntityCache();
        cache.Remember(UserId, """{"timeZone":"Europe/Berlin","meetings":[]}""");

        var zone = await FindAsync(CreateKernel(calls, MeetingsJson), cache, "Calendar.*");

        Assert.Equal("Europe/Berlin", zone?.Id);
        Assert.Empty(calls);
    }

    [Fact]
    public static async Task FindAsync_ListMeetingsRequiresConfirmation_ExpectNullAndCalendarNotRead()
    {
        var calls = new List<(string From, string To)>();

        var zone = await FindAsync(CreateKernel(calls, MeetingsJson), new(), "Calendar.get_meeting");

        Assert.Null(zone);
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"meetings":[]}""")]
    [InlineData("""{"timeZone":"Unknown/Zone","meetings":[]}""")]
    public static async Task FindAsync_CalendarGivesNoTimeZone_ExpectNull(string? meetingsJson)
    {
        var calls = new List<(string From, string To)>();

        var zone = await FindAsync(CreateKernel(calls, meetingsJson), new(), "Calendar.list_meetings");

        Assert.Null(zone);
        Assert.Single(calls);
    }

    [Fact]
    public static async Task FindAsync_CalendarIsNotConnected_ExpectNull()
        =>
        Assert.Null(await FindAsync(new(), new(), "Calendar.list_meetings"));

    [Theory]
    [InlineData(null, "Asia/Jerusalem")]
    [InlineData("Europe/Berlin", "Europe/Berlin")]
    public static async Task Filter_ModelCreatesScheduledRequest_ExpectCalendarTimeZoneUnlessUserNamedOne(string? timeZone, string expectedZone)
    {
        var calls = new List<(string From, string To)>();
        var kernel = CreateKernel(calls, MeetingsJson);

        var schedule = new AgentScheduledRequestPlugin(
            new InMemoryAgentScheduledRequestStore(), UserId, UserId, "en", TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"), new FixedTime());
        kernel.Plugins.Add(schedule.CreatePlugin());

        var filter = new AgentToolInvocationFilter(
            new HashSet<string>(["Calendar.list_meetings"], StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new AgentEntityCache(),
            UserId,
            NullLogger.Instance,
            schedule);

        var function = kernel.Plugins.GetFunction(AgentScheduledRequestPlugin.PluginName, AgentScheduledRequestPlugin.CreateFunctionName);
        var arguments = new KernelArguments { ["text"] = "Send my agenda", ["time"] = "16:30" };
        if (timeZone is not null)
        {
            arguments["timeZone"] = timeZone;
        }

        var context = new AutoFunctionInvocationContext(
            kernel, function, new FunctionResult(function), new ChatHistory(), new(AuthorRole.Assistant, string.Empty))
        {
            Arguments = arguments,
            FunctionCount = 1
        };

        await filter.OnAutoFunctionInvocationAsync(context, static _ => Task.CompletedTask);

        var preview = Assert.Single(filter.CapturedCalls).Arguments;
        Assert.Contains(new AgentActionArgument("scheduleZone", expectedZone), preview);
        Assert.Contains(new AgentActionArgument("scheduleKind", "once"), preview);
        Assert.Contains(new AgentActionArgument("scheduleDate", "2026-02-01"), preview);
        Assert.Equal(timeZone is null ? 1 : 0, calls.Count);
    }

    private static ValueTask<TimeZoneInfo?> FindAsync(Kernel kernel, AgentEntityCache cache, string noConfirmationFunction)
        =>
        AgentUserTimeZoneLoader.FindAsync(
            kernel,
            new HashSet<string>([noConfirmationFunction], StringComparer.OrdinalIgnoreCase),
            cache,
            UserId,
            Now,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

    private static Kernel CreateKernel(List<(string From, string To)> calls, string? meetingsJson)
    {
        var listMeetings = KernelFunctionFactory.CreateFromMethod(
            (string from, string to) =>
            {
                calls.Add((from, to));
                return meetingsJson ?? throw new InvalidOperationException("The calendar is not available");
            },
            AgentUserTimeZoneLoader.ListMeetingsFunctionName);

        var kernel = new Kernel();
        kernel.Plugins.Add(KernelPluginFactory.CreateFromFunctions("Calendar", [listMeetings]));

        return kernel;
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
