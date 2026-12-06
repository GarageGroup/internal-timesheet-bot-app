using System;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra;
using Microsoft.SemanticKernel.ChatCompletion;

namespace GarageGroup.Internal.Timesheet;

// Checks that the chat model answers. The model has no free request to check it with, so a short question is sent,
// and a successful answer is remembered for a while: the health check may be called often and must not spend tokens every time
internal sealed class AgentChatModelHealthPing : IPingSupplier
{
    private static readonly TimeSpan SuccessTtl = TimeSpan.FromMinutes(5);

    private readonly IAgentKernelFactory kernelFactory;

    private readonly TimeProvider timeProvider;

    private long successExpiresAtTicks;

    internal AgentChatModelHealthPing(IAgentKernelFactory kernelFactory, TimeProvider timeProvider)
    {
        this.kernelFactory = kernelFactory;
        this.timeProvider = timeProvider;
    }

    public async ValueTask<Result<Unit, Failure<Unit>>> PingAsync(Unit input, CancellationToken cancellationToken)
    {
        if (timeProvider.GetUtcNow().UtcTicks < Interlocked.Read(ref successExpiresAtTicks))
        {
            return Result.Success<Unit>(default);
        }

        try
        {
            var chat = kernelFactory.Create().GetRequiredService<IChatCompletionService>();
            _ = await chat.GetChatMessageContentAsync("Reply with one word: ok", cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || cancellationToken.IsCancellationRequested is false)
        {
            return Failure.Create(Unit.Value, "The chat model is not available.", exception);
        }

        Interlocked.Exchange(ref successExpiresAtTicks, timeProvider.GetUtcNow().Add(SuccessTtl).UtcTicks);
        return Result.Success<Unit>(default);
    }
}
