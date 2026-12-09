using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduledTaskRunnerTest
{
    private const string Header = "⏰ Read &lt;today&#39;s&gt; report\n";

    private static readonly AgentScheduledTask TaskToRun = new(
        "task1", 15, 27, "Read <today's> report",
        new(AgentScheduleKind.Daily, new(10, 0), "UTC"), DateTimeOffset.UnixEpoch)
    {
        Locale = "en",
        NextRunAt = DateTimeOffset.UnixEpoch.AddDays(1)
    };

    [Fact]
    public static async Task RunAsync_ModelAnswers_ExpectFormattedMessageAndHistory()
    {
        var fixture = new Fixture(new("Answer: <b>two</b>"));
        var status = await fixture.RunAsync();
        var request = Assert.Single(fixture.Chat.Requests);

        Assert.Equal(AgentScheduledTaskRunStatus.Sent, status);
        Assert.True(request.IsScheduledRun);
        Assert.Equal(new(15, 27), request.User);
        Assert.Equal("en", request.Locale);
        Assert.Contains("NOTHING_TO_SEND", request.Text);
        Assert.EndsWith(TaskToRun.Text, request.Text);
        var message = Assert.Single(fixture.Sender.Messages);
        Assert.Equal(27, message.ChatId);
        Assert.Equal(Header + "Answer: <b>two</b>", message.Html);
        Assert.Equal(
            "[System event, not a user message] The scheduled task with the following text has run and its answer was sent to the user:\n" + TaskToRun.Text,
            Assert.Single(fixture.History.UserTexts));
        Assert.Equal("Answer: <b>two</b>", Assert.Single(fixture.History.Answers));
    }

    [Fact]
    public static async Task RunAsync_LongMultilineTaskAndRichAnswer_ExpectShortHeaderInRichMessage()
    {
        var fixture = new Fixture(new("<p>Report</p>"));
        var task = TaskToRun with { Text = "Read\n" + new string('x', 70) };

        Assert.Equal(AgentScheduledTaskRunStatus.Sent, await fixture.RunAsync(task));
        Assert.Equal(
            "<p>⏰ Read " + new string('x', 54) + "…</p><p>Report</p>",
            WebUtility.HtmlDecode(Assert.Single(fixture.Sender.Messages).Html));
    }

    [Theory]
    [InlineData("NOTHING_TO_SEND")]
    [InlineData("  \nNOTHING_TO_SEND  \n")]
    public static async Task RunAsync_ModelReturnsMarker_ExpectNoMessage(string text)
    {
        var fixture = new Fixture(new(text));

        Assert.Equal(AgentScheduledTaskRunStatus.NothingToSend, await fixture.RunAsync());
        Assert.Empty(fixture.Sender.Messages);
        Assert.Empty(fixture.History.Answers);
    }

    [Fact]
    public static async Task RunAsync_ModelPreparesAction_ExpectNoticeWithoutConfirmationOrCancellation()
    {
        var fixture = new Fixture(new(string.Empty, new("action1", new(15, 27), [], DateTimeOffset.UnixEpoch)));

        Assert.Equal(AgentScheduledTaskRunStatus.Sent, await fixture.RunAsync());
        Assert.Empty(fixture.Chat.Confirmed);
        Assert.Empty(fixture.Chat.Cancelled);
        Assert.Equal(Header + "The scheduled task tried to change data. To make this change, ask me in the chat.",
            Assert.Single(fixture.Sender.Messages).Html);
        Assert.Empty(fixture.History.Answers);
    }

    [Fact]
    public static async Task RunAsync_UserNeedsSignIn_ExpectPausedTaskAndNotice()
    {
        var fixture = new Fixture(new(string.Empty)) { Chat = { Failure = new AgentUserNotSignedInException("test") } };
        var token = TestContext.Current.CancellationToken;
        await fixture.Store.AddAsync(TaskToRun, token);

        Assert.Equal(AgentScheduledTaskRunStatus.SignInRequired, await fixture.RunAsync());
        var task = Assert.Single(await fixture.Store.GetAsync(TaskToRun.TelegramUserId, token));
        Assert.True(task.IsPaused);
        Assert.Null(task.NextRunAt);
        Assert.Equal(Header + "The scheduled task is paused. Sign in, then ask me in the chat to resume it.",
            Assert.Single(fixture.Sender.Messages).Html);
    }

    [Theory]
    [InlineData("en-US", "The scheduled task could not be run this time.")]
    [InlineData("ru-RU", "В этот раз выполнить запланированную задачу не удалось.")]
    public static async Task RunAsync_AgentFails_ExpectLocalizedNotice(string locale, string expected)
    {
        var fixture = new Fixture(new(string.Empty))
        {
            Chat = { Failure = new AgentChatException(AgentChatFailureCode.Unknown, "test failure") }
        };

        Assert.Equal(AgentScheduledTaskRunStatus.Failed, await fixture.RunAsync(TaskToRun with { Locale = locale }));
        Assert.Equal(WebUtility.HtmlDecode(Header) + expected, WebUtility.HtmlDecode(Assert.Single(fixture.Sender.Messages).Html));
    }

    [Fact]
    public static async Task RunAsync_SenderFails_ExpectFailedAndOneNoticeAttempt()
    {
        var fixture = new Fixture(new("Answer")) { Sender = { Fail = true } };

        Assert.Equal(AgentScheduledTaskRunStatus.Failed, await fixture.RunAsync());
        Assert.Equal(2, fixture.Sender.Messages.Count);
        Assert.Empty(fixture.History.Answers);
    }

    private sealed class Fixture(AgentChatReply reply)
    {
        public FakeChatService Chat { get; } = new(reply);

        public FakeSender Sender { get; } = new();

        public InMemoryAgentScheduledTaskStore Store { get; } = new();

        public FakeHistory History { get; } = new();

        public ValueTask<AgentScheduledTaskRunStatus> RunAsync(AgentScheduledTask? task = null)
            =>
            new AgentScheduledTaskRunner(Chat, Sender, Store, History, new(TimeZoneInfo.Utc, 1000, 4), NullLogger.Instance)
                .RunAsync(task ?? TaskToRun, TestContext.Current.CancellationToken);
    }

    private sealed class FakeChatService(AgentChatReply reply) : IAgentChatService
    {
        public Exception? Failure { get; set; }

        public List<AgentChatRequest> Requests { get; } = [];

        public List<string> Confirmed { get; } = [];

        public List<string> Cancelled { get; } = [];

        public ValueTask<AgentChatReply> SendAsync(AgentChatRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Failure is { } failure ? throw failure : new(reply);
        }

        public ValueTask<AgentActionOutcome> CancelActionAsync(
            AgentUserContext user, string actionId, CancellationToken cancellationToken)
        {
            Cancelled.Add(actionId);
            return new(new AgentActionOutcome(AgentActionStatus.Cancelled));
        }

        public ValueTask<AgentActionOutcome> ConfirmActionAsync(
            AgentUserContext user, string actionId, string locale, CancellationToken cancellationToken)
        {
            Confirmed.Add(actionId);
            throw new NotSupportedException();
        }

        public ValueTask<string?> FindPendingActionIdAsync(AgentUserContext user, CancellationToken cancellationToken)
            =>
            throw new NotSupportedException();
    }

    private sealed class FakeSender : IAgentScheduledTaskSender
    {
        public bool Fail { get; set; }

        public List<(long ChatId, string Html)> Messages { get; } = [];

        public ValueTask SendAsync(long telegramChatId, AgentRichHtml.Result message, CancellationToken cancellationToken)
        {
            Messages.Add((telegramChatId, message.Html));
            return Fail ? throw new InvalidOperationException("test delivery failure") : default;
        }
    }

    private sealed class FakeHistory : IAgentHistoryStore
    {
        public List<string> UserTexts { get; } = [];

        public List<string> Answers { get; } = [];

        public ValueTask<IReadOnlyList<AgentHistoryMessage>> GetAsync(
            AgentUserContext user, int maxCount, CancellationToken cancellationToken)
            =>
            throw new NotSupportedException();

        public ValueTask AppendAsync(
            AgentUserContext user, string userText, string assistantText, int keepCount, CancellationToken cancellationToken)
        {
            UserTexts.Add(userText);
            Answers.Add(assistantText);
            return default;
        }
    }
}
