using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentScheduleTimerFunctionTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task RunAsync_TimerFires_ExpectDispatcherCalledOnce(bool isPastDue)
    {
        var dispatcher = new FakeDispatcher();
        using var provider = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton<IAgentScheduledRequestDispatcher>(dispatcher)
            .BuildServiceProvider();

        using var cancellation = new CancellationTokenSource();
        var context = new FakeFunctionContext(provider, cancellation.Token);

        await AgentScheduleTimerFunction.RunAsync(new() { IsPastDue = isPastDue }, context);

        Assert.Equal([cancellation.Token], dispatcher.Tokens);
    }

    private sealed class FakeDispatcher : IAgentScheduledRequestDispatcher
    {
        public List<CancellationToken> Tokens { get; } = [];

        public ValueTask<AgentScheduledRequestDispatchResult> RunDueAsync(CancellationToken cancellationToken)
        {
            Tokens.Add(cancellationToken);
            return new(new AgentScheduledRequestDispatchResult(1, 2, 3, 4));
        }
    }

    private sealed class FakeFunctionContext(IServiceProvider serviceProvider, CancellationToken cancellationToken) : FunctionContext
    {
        public override IServiceProvider InstanceServices { get; set; } = serviceProvider;

        public override CancellationToken CancellationToken { get; } = cancellationToken;

        public override string InvocationId => "invocation";

        public override string FunctionId => "function";

        public override TraceContext TraceContext => throw new NotSupportedException();

        public override BindingContext BindingContext => throw new NotSupportedException();

        public override RetryContext RetryContext => throw new NotSupportedException();

        public override FunctionDefinition FunctionDefinition => throw new NotSupportedException();

        public override IDictionary<object, object> Items { get; set; } = new Dictionary<object, object>();

        public override IInvocationFeatures Features => throw new NotSupportedException();
    }
}
