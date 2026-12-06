using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra;

namespace GarageGroup.Internal.Timesheet;

// Checks services the agent cannot work without by requesting their addresses through API Management.
// Every address must answer with a success status; a health check answer must not report an unhealthy service
internal sealed class AgentHttpHealthPing : IPingSupplier
{
    private const string SubscriptionKeyHeaderName = "Ocp-Apim-Subscription-Key";

    private const string UnhealthyStatus = "Unhealthy";

    private readonly HttpClient httpClient;

    private readonly IReadOnlyList<AgentHttpHealthTarget> targets;

    internal AgentHttpHealthPing(HttpClient httpClient, IReadOnlyList<AgentHttpHealthTarget> targets)
    {
        this.httpClient = httpClient;
        this.targets = targets;
    }

    public async ValueTask<Result<Unit, Failure<Unit>>> PingAsync(Unit input, CancellationToken cancellationToken)
    {
        foreach (var target in targets)
        {
            var failure = await PingTargetAsync(target, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                return failure.Value;
            }
        }

        return Result.Success<Unit>(default);
    }

    private async ValueTask<Failure<Unit>?> PingTargetAsync(AgentHttpHealthTarget target, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target.Url);
            if (string.IsNullOrEmpty(target.SubscriptionKey) is false)
            {
                request.Headers.Add(SubscriptionKeyHeaderName, target.SubscriptionKey);
            }

            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode is false)
            {
                return Failure.Create(Unit.Value, $"{target.Name} answered {(int)response.StatusCode}.");
            }

            if (target.IsHealthCheck is false)
            {
                return null;
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return content.Contains(UnhealthyStatus, StringComparison.OrdinalIgnoreCase)
                ? Failure.Create(Unit.Value, $"{target.Name} reports that it is unhealthy.")
                : null;
        }
        catch (Exception exception) when (exception is HttpRequestException || exception is OperationCanceledException && cancellationToken.IsCancellationRequested is false)
        {
            // The address is not put into the message: a failure message may be shown in the health check answer
            return Failure.Create(Unit.Value, $"{target.Name} is not available.", exception);
        }
    }
}

// IsHealthCheck marks an address that returns a health report, where a success status alone is not enough
internal sealed record class AgentHttpHealthTarget(string Name, Uri Url, string? SubscriptionKey, bool IsHealthCheck);
