using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet.Test;

internal sealed class InMemoryAgentScheduledRequestStore : IAgentScheduledRequestStore
{
    private readonly object gate = new();

    private readonly Dictionary<(long UserId, string Id), AgentScheduledRequest> requests = [];

    private long version;

    public ValueTask<IReadOnlyList<AgentScheduledRequest>> GetAsync(long telegramUserId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            return new([.. requests.Values.Where(request => request.TelegramUserId == telegramUserId)
                .OrderBy(static request => request.CreatedAt).ThenBy(static request => request.Id, StringComparer.Ordinal)]);
        }
    }

    public ValueTask AddAsync(
        AgentScheduledRequest request, CancellationToken cancellationToken, int maxCount = AgentMessageOption.DefaultMaxScheduledRequestCount)
    {
        if (AgentScheduledRequest.IsValidId(request.Id) is false)
        {
            throw new ArgumentException("The request ID must contain 1 to 64 ASCII letters or digits.", nameof(request));
        }

        if (AgentScheduleValidator.GetError(request.Schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(request));
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (requests.Keys.Count(key => key.UserId == request.TelegramUserId) >= maxCount)
            {
                throw new InvalidOperationException(IAgentScheduledRequestStore.RequestLimitError(maxCount));
            }

            requests.Add((request.TelegramUserId, request.Id), WithNewVersion(request));
        }

        return default;
    }

    public ValueTask<bool> DeleteAsync(long telegramUserId, string requestId, CancellationToken cancellationToken)
    {
        if (AgentScheduledRequest.IsValidId(requestId) is false)
        {
            return new(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            return new(requests.Remove((telegramUserId, requestId)));
        }
    }

    public ValueTask<bool> UpdateAsync(AgentScheduledRequest request, CancellationToken cancellationToken)
    {
        if (AgentScheduledRequest.IsValidId(request.Id) is false)
        {
            return new(false);
        }

        if (AgentScheduleValidator.GetError(request.Schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(request));
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var key = (request.TelegramUserId, request.Id);
            if (requests.TryGetValue(key, out var stored) is false || stored.Version != request.Version)
            {
                return new(false);
            }

            requests[key] = WithNewVersion(stored with { Text = request.Text, Schedule = request.Schedule, NextRunAt = request.NextRunAt });
            return new(true);
        }
    }

    public ValueTask<bool> SetPausedAsync(
        long telegramUserId, string requestId, bool isPaused, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
    {
        if (AgentScheduledRequest.IsValidId(requestId) is false)
        {
            return new(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var key = (telegramUserId, requestId);
            if (requests.TryGetValue(key, out var request) is false)
            {
                return new(false);
            }

            requests[key] = WithNewVersion(request with { IsPaused = isPaused, NextRunAt = nextRunAt });
            return new(true);
        }
    }

    public ValueTask<IReadOnlyList<AgentScheduledRequest>> GetDueAsync(
        DateTimeOffset now, int maxCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            return new([.. requests.Values.Where(request => request.IsPaused is false && request.NextRunAt <= now)
                .OrderBy(static request => request.NextRunAt)
                .ThenBy(static request => request.TelegramUserId)
                .ThenBy(static request => request.Id, StringComparer.Ordinal)
                .Take(maxCount)]);
        }
    }

    public ValueTask<bool> TryClaimAsync(
        AgentScheduledRequest request, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
    {
        if (AgentScheduledRequest.IsValidId(request.Id) is false)
        {
            return new(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var key = (request.TelegramUserId, request.Id);
            if (requests.TryGetValue(key, out var stored) is false || stored.Version != request.Version)
            {
                return new(false);
            }

            if (nextRunAt is null)
            {
                _ = requests.Remove(key);
            }
            else
            {
                requests[key] = WithNewVersion(stored with { NextRunAt = nextRunAt });
            }

            return new(true);
        }
    }

    private AgentScheduledRequest WithNewVersion(AgentScheduledRequest request)
        =>
        request with { Version = (++version).ToString(CultureInfo.InvariantCulture), NextRunAt = request.NextRunAt?.ToUniversalTime() };
}
