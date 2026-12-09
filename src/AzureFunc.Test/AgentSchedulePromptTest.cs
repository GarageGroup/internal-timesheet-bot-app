using System;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentSchedulePromptTest
{
    [Theory]
    [InlineData(false, "Before\r\nAfter")]
    [InlineData(true, "Before\r\nScheduled requests\r\nAfter")]
    public static void Apply_OrderedMarkers_ExpectPromptForSwitch(bool enabled, string expected)
    {
        const string prompt = "Before\r\n[[Schedule:start]]\r\nScheduled requests\r\n[[Schedule:end]]\r\nAfter";

        Assert.Equal(expected, AgentSchedulePrompt.Apply(prompt, enabled, NullLogger.Instance));
    }

    [Fact]
    public static void Apply_NoMarkerLines_ExpectOriginalPromptWithoutWarning()
    {
        const string prompt = "Before [[Schedule:start]]\n [[Schedule:end]]\nAfter";
        var logger = new WarningLogger();

        Assert.Equal(prompt, AgentSchedulePrompt.Apply(prompt, false, logger));
        Assert.Equal(0, logger.WarningCount);
    }

    [Theory]
    [InlineData("[[Schedule:start]]\nScheduled requests")]
    [InlineData("Scheduled requests\n[[Schedule:end]]")]
    [InlineData("[[Schedule:end]]\nScheduled requests\n[[Schedule:start]]")]
    public static void Apply_InvalidMarkers_ExpectOriginalPromptAndOneWarning(string prompt)
    {
        var logger = new WarningLogger();

        Assert.Equal(prompt, AgentSchedulePrompt.Apply(prompt, false, logger));
        Assert.Equal(1, logger.WarningCount);
    }

    [Fact]
    public static void Apply_PackagedPromptWithSwitchOff_ExpectNoScheduleSection()
    {
        var prompt = AgentPromptProvider.ReadPackagedTemplate();
        var start = prompt.IndexOf("[[Schedule:start]]", StringComparison.Ordinal);
        var end = prompt.IndexOf("[[Schedule:end]]", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);

        var actual = AgentSchedulePrompt.Apply(prompt, false, NullLogger.Instance);

        Assert.DoesNotContain("Schedule", actual);
        Assert.DoesNotContain("list-scheduled-requests", actual);
    }

    private sealed class WarningLogger : ILogger
    {
        internal int WarningCount { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel is LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                WarningCount++;
            }
        }
    }
}
