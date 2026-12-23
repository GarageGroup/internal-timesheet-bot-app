using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentChatServiceTest
{
    private static readonly AgentUserContext User = new(TelegramUserId: 15, TelegramChatId: 27);

    private static readonly AgentMessageOption Option = new(TimeZoneInfo.Utc, MaxTextLength: 20, MaxHistoryMessageCount: 4);

    [Theory]
    [InlineData("Начинаю обработку сотрудников, это займёт некоторое время.")]
    [InlineData("Выполняю…")]
    [InlineData("Сейчас проверю.")]
    [InlineData("Подождите немного, формирую отчёт.")]
    [InlineData("I'm working on it.")]
    public static async Task SendAsync_ProgressOnly_ExpectContinuationAndOnlyFinalTurnSaved(string progress)
    {
        var chat = new FakeChatCompletionService(progress, "Готово");
        var store = new FakeHistoryStore([]);
        var service = CreateService(chat, store);

        var result = await service.SendAsync(new(User, "отчёт", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal("Готово", result.Text);
        Assert.Equal(2, chat.Histories.Count);
        Assert.Equal(progress, chat.Histories[1][^2].Item2);
        Assert.Equal(AgentChatService.ProgressEvent, chat.Histories[1][^1].Item2);
        Assert.Equal([(User, "отчёт", "Готово", 4)], store.Appended);
    }

    [Theory]
    [InlineData("Сейчас проверю. За какой период?")]
    [InlineData("Выполняю. Итог: 2 дня")]
    [InlineData("Выполняю проверку по расписанию каждую пятницу.")]
    public static void IsProgressReply_ContainsMoreThanProgress_ExpectFalse(string reply)
        =>
        Assert.False(AgentChatService.IsProgressReply(reply));

    [Fact]
    public static async Task SendAsync_RepeatedProgress_ExpectTwoRetriesAndNoSavedReply()
    {
        var chat = new FakeChatCompletionService("Выполняю");
        var store = new FakeHistoryStore([]);
        var service = CreateService(chat, store);

        var exception = await Assert.ThrowsAsync<AgentChatException>(
            async () => await service.SendAsync(new(User, "отчёт", "ru"), TestContext.Current.CancellationToken));

        Assert.Equal(AgentChatFailureCode.IncompleteResponse, exception.FailureCode);
        Assert.Equal(3, chat.Histories.Count);
        Assert.Empty(store.Appended);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public static async Task SendAsync_ProgressAfterWriteRequest_ExpectNoReplay(bool immediate)
    {
        var chat = new FakeChatCompletionService("Выполняю");
        var calls = 0;
        var update = KernelFunctionFactory.CreateFromMethod(() => ++calls, "update-profile");
        var tools = new FakeToolLoader(null, [KernelPluginFactory.CreateFromFunctions("Settings", [update])]);
        var settings = new HashSet<string> { "Settings.update-profile" };
        var service = CreateService(chat, new FakeHistoryStore([]), tools,
            noConfirmation: immediate ? settings : null, userSettings: settings);
        chat.Invoke = async (kernel, history, token) =>
        {
            var function = kernel.Plugins["Settings"]["update-profile"];
            var context = new AutoFunctionInvocationContext(
                kernel, function, new FunctionResult(function), history, new(AuthorRole.Assistant, string.Empty))
            {
                Arguments = new(),
                FunctionCount = 1
            };
            await Assert.Single(kernel.AutoFunctionInvocationFilters).OnAutoFunctionInvocationAsync(
                context, async invocation => invocation.Result = await function.InvokeAsync(kernel, invocation.Arguments, token));
        };

        var request = new AgentChatRequest(User, "update", "en");
        if (immediate)
        {
            var exception = await Assert.ThrowsAsync<AgentChatException>(
                async () => await service.SendAsync(request, TestContext.Current.CancellationToken));

            Assert.Equal(AgentChatFailureCode.IncompleteResponse, exception.FailureCode);
            Assert.Equal(1, calls);
        }
        else
        {
            var reply = await service.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.NotNull(reply.Action);
            Assert.Equal(0, calls);
        }

        Assert.Single(chat.Histories);
    }

    [Fact]
    public static async Task SendAsync_ModelReturnsText_ExpectReplyAndSavedTurn()
    {
        var chatCompletion = new FakeChatCompletionService("  <b>8 ч</b>  ");
        var historyStore = new FakeHistoryStore([new(true, "привет"), new(false, "здравствуйте")]);
        var service = CreateService(chatCompletion, historyStore);

        var actual = await service.SendAsync(new(User, " сколько сегодня? ", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal("<b>8 ч</b>", actual.Text);

        var history = Assert.Single(chatCompletion.Histories);
        Assert.Equal(
            [
                (AuthorRole.System, "date=2026-11-27 day=Friday zone=UTC locale=ru language=русский"),
                (AuthorRole.User, "привет"),
                (AuthorRole.Assistant, "здравствуйте"),
                (AuthorRole.User, "сколько сегодня?")
            ],
            history);

        Assert.Equal([(User, "сколько сегодня?", "<b>8 ч</b>", 4)], historyStore.Appended);
        Assert.Equal(4, historyStore.RequestedMaxCount);
    }

    [Fact]
    public static async Task SendAsync_MessageIsTooLong_ExpectMessageTooLongFailureAndModelIsNotCalled()
    {
        var chatCompletion = new FakeChatCompletionService("ok");
        var service = CreateService(chatCompletion, new FakeHistoryStore([]));

        var exception = await Assert.ThrowsAsync<AgentChatException>(
            async () => await service.SendAsync(new(User, new string('a', 21), "ru"), TestContext.Current.CancellationToken));

        Assert.Equal(AgentChatFailureCode.MessageTooLong, exception.FailureCode);
        Assert.Empty(chatCompletion.Histories);
    }

    [Fact]
    public static async Task SendAsync_ModelReturnsEmptyText_ExpectEmptyResponseFailureAndTurnIsNotSaved()
    {
        var historyStore = new FakeHistoryStore([]);
        var service = CreateService(new FakeChatCompletionService("   "), historyStore);

        var exception = await Assert.ThrowsAsync<AgentChatException>(
            async () => await service.SendAsync(new(User, "привет", "ru"), TestContext.Current.CancellationToken));

        Assert.Equal(AgentChatFailureCode.EmptyResponse, exception.FailureCode);
        Assert.Empty(historyStore.Appended);
    }

    [Fact]
    public static async Task SendAsync_ModelFails_ExpectUnknownFailureAndTurnIsNotSaved()
    {
        var historyStore = new FakeHistoryStore([]);
        var service = CreateService(new FakeChatCompletionService(new InvalidOperationException("model failure")), historyStore);

        var exception = await Assert.ThrowsAsync<AgentChatException>(
            async () => await service.SendAsync(new(User, "привет", "ru"), TestContext.Current.CancellationToken));

        Assert.Equal(AgentChatFailureCode.Unknown, exception.FailureCode);
        Assert.Empty(historyStore.Appended);
    }

    [Fact]
    public static async Task SendAsync_UserIsNotSignedIn_ExpectNotSignedInExceptionAndModelIsNotCalled()
    {
        var chatCompletion = new FakeChatCompletionService("ok");
        var service = CreateService(
            chatCompletion, new FakeHistoryStore([]), new FakeToolLoader(new AgentUserNotSignedInException("api://timesheet")));

        _ = await Assert.ThrowsAsync<AgentUserNotSignedInException>(
            async () => await service.SendAsync(new(User, "привет", "ru"), TestContext.Current.CancellationToken));

        Assert.Empty(chatCompletion.Histories);
    }

    [Fact]
    public static async Task SendAsync_ScheduledRun_ExpectFreshHistoryAndReadOnlyExecution()
    {
        var chatCompletion = new FakeChatCompletionService("ok");
        var historyStore = new FakeHistoryStore([new(true, "earlier message")]);
        var readCount = 0;
        var writeCount = 0;
        var read = KernelFunctionFactory.CreateFromMethod(() => ++readCount, "read");
        var write = KernelFunctionFactory.CreateFromMethod(() => ++writeCount, "write");
        var profile = KernelFunctionFactory.CreateFromMethod(() => ++writeCount, "update-profile");
        var tools = new FakeToolLoader(null,
        [
            KernelPluginFactory.CreateFromFunctions("Reads", [read, profile]),
            KernelPluginFactory.CreateFromFunctions("Writes", [write])
        ]);
        var service = CreateService(
            chatCompletion, historyStore, tools, new InMemoryAgentScheduledRequestStore(),
            new HashSet<string> { AgentToolInvocationFilter.GetKey("Reads", "*") },
            new HashSet<string> { AgentToolInvocationFilter.GetKey("Reads", "update-profile") });

        chatCompletion.Invoke = async (kernel, history, cancellationToken) =>
        {
            Assert.Equal(["Reads.read", "Writes.write"], GetFunctions(kernel));
            var filter = Assert.Single(kernel.AutoFunctionInvocationFilters);

            foreach (var function in new[] { kernel.Plugins["Reads"]["read"], kernel.Plugins["Writes"]["write"] })
            {
                var context = new AutoFunctionInvocationContext(
                    kernel, function, new FunctionResult(function), history, new(AuthorRole.Assistant, string.Empty))
                {
                    Arguments = new(),
                    FunctionCount = 1
                };

                await filter.OnAutoFunctionInvocationAsync(
                    context, async invocation => invocation.Result = await function.InvokeAsync(
                        kernel, invocation.Arguments, cancellationToken));
            }
        };

        var token = TestContext.Current.CancellationToken;
        var reply = await service.SendAsync(new(User, "scheduled text", "en") { IsScheduledRun = true }, token);

        Assert.Equal(1, readCount);
        Assert.Equal(0, writeCount);
        Assert.Equal("write", Assert.Single(Assert.IsType<AgentPendingAction>(reply.Action).Calls).FunctionName);
        Assert.Null(await service.FindPendingActionIdAsync(User, token));
        Assert.Equal(0, historyStore.RequestedMaxCount);
        Assert.Empty(historyStore.Appended);
        Assert.Equal(
            [
                (AuthorRole.System, "date=2026-11-27 day=Friday zone=UTC locale=en language=английский (English)\n" + AgentUserRulePrompt.Build([])),
                (AuthorRole.User, "scheduled text")
            ],
            Assert.Single(chatCompletion.Histories));
    }

    [Fact]
    public static async Task SendAsync_ScheduleDisabled_ExpectOrdinaryPromptAndFunctions()
    {
        var chatCompletion = new FakeChatCompletionService("ok");
        var profile = KernelFunctionFactory.CreateFromMethod(static () => "ok", "update-profile");
        var tools = new FakeToolLoader(null, [KernelPluginFactory.CreateFromFunctions("Settings", [profile])]);
        var service = CreateService(
            chatCompletion, new FakeHistoryStore([]), tools,
            userSettings: new HashSet<string> { AgentToolInvocationFilter.GetKey("Settings", "update-profile") });
        chatCompletion.Invoke = (kernel, _, _) =>
        {
            var functions = GetFunctions(kernel);
            Assert.Contains("Settings.update-profile", functions);
            Assert.Equal(
                AgentUserRulePlugin.Create(new InMemoryAgentUserRuleStore(), User.TelegramUserId, TimeProvider.System)
                    .Select(static function => $"Rules.{function.Name}").Append("Settings.update-profile").Order(),
                functions);
            return Task.CompletedTask;
        };

        _ = await service.SendAsync(new(User, "ordinary text", "en"), TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                (AuthorRole.System, "date=2026-11-27 day=Friday zone=UTC locale=en language=английский (English)\n" + AgentUserRulePrompt.Build([])),
                (AuthorRole.User, "ordinary text")
            ],
            Assert.Single(chatCompletion.Histories));
    }

    private static string[] GetFunctions(Kernel kernel)
        =>
        [.. kernel.Plugins.SelectMany(static plugin => plugin.Select(function => $"{plugin.Name}.{function.Name}")).Order()];

    private static AgentChatService CreateService(
        FakeChatCompletionService chatCompletion, FakeHistoryStore historyStore, FakeToolLoader? toolLoader = null,
        IAgentScheduledRequestStore? scheduleStore = null, IReadOnlySet<string>? noConfirmation = null,
        IReadOnlySet<string>? userSettings = null)
        =>
        new(
            new FakeKernelFactory(chatCompletion),
            toolLoader ?? new FakeToolLoader(null),
            historyStore,
            new InMemoryAgentActionStore(),
            new AgentEntityCache(),
            CreatePromptProvider(withRules: userSettings is not null),
            new(Option, noConfirmation ?? new HashSet<string>(), TimeSpan.FromMinutes(10))
            {
                UserSettingsFunctions = userSettings ?? new HashSet<string>()
            },
            TimeProvider.System,
            NullLogger.Instance,
            userSettings is null ? null : new InMemoryAgentUserRuleStore(),
            scheduleStore);

    private static AgentPromptProvider CreatePromptProvider(bool withRules)
        =>
        new(
            "date={{Today}} day={{DayOfWeek}} zone={{TimeZone}} locale={{Locale}} language={{Language}}" +
            (withRules ? "\n[[Schedule:start]]\nSchedule instructions\n[[Schedule:end]]" : string.Empty),
            TimeZoneInfo.Utc,
            new FixedTimeProvider(new(2026, 11, 27, 16, 30, 0, TimeSpan.Zero)));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
            =>
            now;
    }

    private sealed class FakeKernelFactory(IChatCompletionService chatCompletion) : IAgentKernelFactory
    {
        public Kernel Create()
        {
            var builder = Kernel.CreateBuilder();
            _ = builder.Services.AddSingleton(chatCompletion);

            return builder.Build();
        }
    }

    private sealed class FakeToolLoader(Exception? failure, IReadOnlyList<KernelPlugin>? plugins = null) : IAgentToolLoader
    {
        public ValueTask<AgentToolSet> LoadAsync(AgentUserContext user, CancellationToken cancellationToken)
            =>
            failure is null ? new(new AgentToolSet(plugins ?? [], [])) : throw failure;
    }

    private sealed class FakeHistoryStore(IReadOnlyList<AgentHistoryMessage> messages) : IAgentHistoryStore
    {
        public List<(AgentUserContext User, string UserText, string AssistantText, int KeepCount)> Appended { get; } = [];

        public int RequestedMaxCount { get; private set; }

        public ValueTask<IReadOnlyList<AgentHistoryMessage>> GetAsync(
            AgentUserContext user, int maxCount, CancellationToken cancellationToken)
        {
            RequestedMaxCount = maxCount;
            return new(messages);
        }

        public ValueTask AppendAsync(
            AgentUserContext user, string userText, string assistantText, int keepCount, CancellationToken cancellationToken)
        {
            Appended.Add((user, userText, assistantText, keepCount));
            return default;
        }
    }

    private sealed class FakeChatCompletionService : IChatCompletionService
    {
        private readonly Queue<string> replies = new();

        private readonly Exception? failure;

        internal FakeChatCompletionService(params string[] replies)
            =>
            this.replies = new(replies);

        internal FakeChatCompletionService(Exception failure)
            =>
            this.failure = failure;

        public List<(AuthorRole Role, string? Content)[]> Histories { get; } = [];

        public Func<Kernel, ChatHistory, CancellationToken, Task>? Invoke { get; set; }

        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

        public async Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default)
        {
            Histories.Add([.. chatHistory.Select(static message => (message.Role, message.Content))]);

            if (Invoke is not null)
            {
                await Invoke(kernel!, chatHistory, cancellationToken);
            }

            return failure is null ? [new(AuthorRole.Assistant, replies.Count > 1 ? replies.Dequeue() : replies.Peek())] : throw failure;
        }

        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default)
            =>
            throw new NotSupportedException();
    }
}
