using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet.Test;

internal sealed class InMemoryAgentScheduledTaskStore : IAgentScheduledTaskStore
{
    private readonly object gate = new();

    private readonly Dictionary<(long UserId, string Id), AgentScheduledTask> tasks = [];

    private long version;

    public ValueTask<IReadOnlyList<AgentScheduledTask>> GetAsync(long telegramUserId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            return new([.. tasks.Values.Where(task => task.TelegramUserId == telegramUserId)
                .OrderBy(static task => task.CreatedAt).ThenBy(static task => task.Id, StringComparer.Ordinal)]);
        }
    }

    public ValueTask AddAsync(AgentScheduledTask task, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(task.Id) is false)
        {
            throw new ArgumentException("The task ID must contain 1 to 64 ASCII letters or digits.", nameof(task));
        }

        if (AgentScheduleValidator.GetError(task.Schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(task));
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (tasks.Keys.Count(key => key.UserId == task.TelegramUserId) >= IAgentScheduledTaskStore.MaxTaskCount)
            {
                throw new InvalidOperationException(IAgentScheduledTaskStore.TaskLimitError);
            }

            tasks.Add((task.TelegramUserId, task.Id), WithNewVersion(task));
        }

        return default;
    }

    public ValueTask<bool> DeleteAsync(long telegramUserId, string taskId, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(taskId) is false)
        {
            return new(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            return new(tasks.Remove((telegramUserId, taskId)));
        }
    }

    public ValueTask<bool> UpdateAsync(AgentScheduledTask task, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(task.Id) is false)
        {
            return new(false);
        }

        if (AgentScheduleValidator.GetError(task.Schedule) is { } error)
        {
            throw new ArgumentException(error, nameof(task));
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var key = (task.TelegramUserId, task.Id);
            if (tasks.TryGetValue(key, out var stored) is false || stored.Version != task.Version)
            {
                return new(false);
            }

            tasks[key] = WithNewVersion(stored with { Text = task.Text, Schedule = task.Schedule, NextRunAt = task.NextRunAt });
            return new(true);
        }
    }

    public ValueTask<bool> SetPausedAsync(
        long telegramUserId, string taskId, bool isPaused, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(taskId) is false)
        {
            return new(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var key = (telegramUserId, taskId);
            if (tasks.TryGetValue(key, out var task) is false)
            {
                return new(false);
            }

            tasks[key] = WithNewVersion(task with { IsPaused = isPaused, NextRunAt = nextRunAt });
            return new(true);
        }
    }

    public ValueTask<IReadOnlyList<AgentScheduledTask>> GetDueAsync(
        DateTimeOffset now, int maxCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            return new([.. tasks.Values.Where(task => task.IsPaused is false && task.NextRunAt <= now)
                .OrderBy(static task => task.NextRunAt)
                .ThenBy(static task => task.TelegramUserId)
                .ThenBy(static task => task.Id, StringComparer.Ordinal)
                .Take(maxCount)]);
        }
    }

    public ValueTask<bool> TryClaimAsync(
        AgentScheduledTask task, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
    {
        if (AgentScheduledTask.IsValidId(task.Id) is false)
        {
            return new(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var key = (task.TelegramUserId, task.Id);
            if (tasks.TryGetValue(key, out var stored) is false || stored.Version != task.Version)
            {
                return new(false);
            }

            if (nextRunAt is null)
            {
                _ = tasks.Remove(key);
            }
            else
            {
                tasks[key] = WithNewVersion(stored with { NextRunAt = nextRunAt });
            }

            return new(true);
        }
    }

    private AgentScheduledTask WithNewVersion(AgentScheduledTask task)
        =>
        task with { Version = (++version).ToString(CultureInfo.InvariantCulture), NextRunAt = task.NextRunAt?.ToUniversalTime() };
}
