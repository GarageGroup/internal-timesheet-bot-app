using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentHealthPingTest
{
    private const string HealthyReport = "Status: Healthy\nServices:\n  DataverseApi: Healthy\n";

    private const string UnhealthyReport = "Status: Unhealthy\nServices:\n  DataverseApi: Unhealthy\n";

    private static readonly AgentHttpHealthTarget TimesheetTarget = new(
        "Timesheet API", new("https://apim.example/health/timesheet"), "health-key", IsHealthCheck: true);

    private static readonly AgentHttpHealthTarget SpecificationTarget = new(
        "Timesheet specification", new("https://apim.example/swagger/timesheet/swagger.json"), "swagger-key", IsHealthCheck: false);

    [Fact]
    public static async Task HttpPingAsync_AllTargetsAnswer_ExpectSuccessAndEveryTargetRequestedWithItsKey()
    {
        var handler = new FakeHttpMessageHandler(
            static request => request.RequestUri?.AbsolutePath is "/health/timesheet"
                ? Text(HealthyReport)
                : FakeHttpMessageHandler.Json("{}"));
        var ping = new AgentHttpHealthPing(new(handler), [TimesheetTarget, SpecificationTarget]);

        var actual = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(actual.IsSuccess);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://apim.example/health/timesheet", handler.Requests[0].Uri.AbsoluteUri);
        Assert.Equal("health-key", handler.Requests[0].SubscriptionKey);
        Assert.Equal("https://apim.example/swagger/timesheet/swagger.json", handler.Requests[1].Uri.AbsoluteUri);
        Assert.Equal("swagger-key", handler.Requests[1].SubscriptionKey);
        Assert.All(handler.Requests, static request => Assert.Null(request.Authorization));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public static async Task HttpPingAsync_TargetAnswersWithFailureStatus_ExpectFailureThatNamesTheTarget(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler(
            request => request.RequestUri?.AbsolutePath is "/health/timesheet" ? Text(HealthyReport) : new(status));
        var ping = new AgentHttpHealthPing(new(handler), [TimesheetTarget, SpecificationTarget]);

        var actual = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(actual.IsFailure);
        var message = actual.FailureOrThrow().FailureMessage;
        Assert.Contains("Timesheet specification", message);
        Assert.Contains(((int)status).ToString(), message);
    }

    [Fact]
    public static async Task HttpPingAsync_HealthCheckReportsUnhealthyWithSuccessStatus_ExpectFailure()
    {
        var handler = new FakeHttpMessageHandler(static _ => Text(UnhealthyReport));
        var ping = new AgentHttpHealthPing(new(handler), [TimesheetTarget, SpecificationTarget]);

        var actual = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(actual.IsFailure);
        Assert.Contains("Timesheet API", actual.FailureOrThrow().FailureMessage);
        // The first failure is enough: the other targets are not requested
        Assert.Single(handler.Requests);
    }

    [Fact]
    public static async Task HttpPingAsync_SpecificationContainsTheWordUnhealthy_ExpectSuccess()
    {
        // Only a health report is read: a specification may have any text
        var handler = new FakeHttpMessageHandler(static _ => FakeHttpMessageHandler.Json("""{"description":"Unhealthy"}"""));
        var ping = new AgentHttpHealthPing(new(handler), [SpecificationTarget]);

        var actual = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(actual.IsSuccess);
    }

    [Fact]
    public static async Task HttpPingAsync_TargetIsNotReachable_ExpectFailureWithoutAddressAndKey()
    {
        var handler = new FakeHttpMessageHandler(static _ => throw new HttpRequestException("Connection refused (apim.example:443)"));
        var ping = new AgentHttpHealthPing(new(handler), [TimesheetTarget]);

        var actual = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(actual.IsFailure);
        var message = actual.FailureOrThrow().FailureMessage;
        Assert.Contains("Timesheet API", message);
        Assert.DoesNotContain("apim.example", message);
        Assert.DoesNotContain("health-key", message);
    }

    [Fact]
    public static async Task HttpPingAsync_NoTargets_ExpectSuccess()
    {
        var handler = new FakeHttpMessageHandler(static _ => new(HttpStatusCode.InternalServerError));
        var ping = new AgentHttpHealthPing(new(handler), []);

        var actual = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(actual.IsSuccess);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public static async Task ChatModelPingAsync_ModelAnswers_ExpectSuccessAndOneRequestWhileTheAnswerIsFresh()
    {
        var chat = new CountingChatCompletionService();
        var time = new MutableTime(new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        var ping = new AgentChatModelHealthPing(new FakeKernelFactory(chat), time);

        var first = await ping.PingAsync(default, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(4));
        var second = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(1, chat.CallCount);

        time.Advance(TimeSpan.FromMinutes(2));
        var third = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(third.IsSuccess);
        Assert.Equal(2, chat.CallCount);
    }

    [Fact]
    public static async Task ChatModelPingAsync_ModelFails_ExpectFailureThatIsNotRemembered()
    {
        var chat = new CountingChatCompletionService { Exception = new HttpRequestException("401 from the model endpoint") };
        var time = new MutableTime(new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        var ping = new AgentChatModelHealthPing(new FakeKernelFactory(chat), time);

        var failed = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(failed.IsFailure);
        Assert.Equal("The chat model is not available.", failed.FailureOrThrow().FailureMessage);

        chat.Exception = null;
        var recovered = await ping.PingAsync(default, TestContext.Current.CancellationToken);

        Assert.True(recovered.IsSuccess);
        Assert.Equal(2, chat.CallCount);
    }

    private static HttpResponseMessage Text(string text)
        =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(text)
        };

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset now = now;

        public override DateTimeOffset GetUtcNow()
            =>
            now;

        public void Advance(TimeSpan time)
            =>
            now = now.Add(time);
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

    private sealed class CountingChatCompletionService : IChatCompletionService
    {
        public int CallCount { get; private set; }

        public Exception? Exception { get; set; }

        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;

            return Exception is null
                ? Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant, "ok")])
                : Task.FromException<IReadOnlyList<ChatMessageContent>>(Exception);
        }

        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
