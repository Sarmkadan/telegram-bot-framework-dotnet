#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;

namespace TelegramBotFramework.Strategies;

/// <summary>
/// An in-memory rate limiting strategy that uses a sliding window approach.
/// This implementation is suitable for single-instance applications or for testing purposes.
/// For distributed applications, a distributed cache (e.g., Redis) should be used.
/// </summary>
public sealed class InMemoryRateLimitingStrategy : IRateLimitingStrategy, IInMemoryRateLimitingStrategy
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<DateTime>> _requests = new();
    private readonly object _lock = new();
    private DateTime _lastSweep = DateTime.MinValue;

    /// <summary>
    /// Gets the number of identifiers currently tracked. Used by tests to observe eviction.
    /// </summary>
    internal int TrackedIdentifierCount => _requests.Count;

    /// <inheritdoc/>
    public bool IsRequestAllowed(string identifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);

        lock (_lock)
        {
            var now = DateTime.UtcNow;
            var window = TimeSpan.FromMinutes(1);
            SweepExpired(now, window);
            PruneIdentifier(identifier, now - window);
            var queue = _requests.GetOrAdd(identifier, _ => new ConcurrentQueue<DateTime>());

            // Default window: 1 minute, default limit: 30
            if (queue.Count < 30)
            {
                queue.Enqueue(now);
                return true;
            }

            return false;
        }
    }

    /// <inheritdoc/>
    public int GetRemainingRequests(string identifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);

        lock (_lock)
        {
            PruneIdentifier(identifier, DateTime.UtcNow - TimeSpan.FromMinutes(1));
            if (!_requests.TryGetValue(identifier, out var queue))
                return 30;

            return Math.Max(0, 30 - queue.Count);
        }
    }

    /// <summary>
    /// Checks if an action is allowed for a given key within a specified limit and interval.
    /// </summary>
    public Task<bool> IsActionAllowedAsync(string key, int limit, TimeSpan interval, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        lock (_lock)
        {
            var now = DateTime.UtcNow;
            SweepExpired(now, interval);
            PruneIdentifier(key, now - interval);
            var queue = _requests.GetOrAdd(key, _ => new ConcurrentQueue<DateTime>());

            if (queue.Count < limit)
            {
                queue.Enqueue(now);
                return Task.FromResult(true);
            }

            PruneIdentifier(key, now - interval);
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// Drops timestamps at or before <paramref name="cutoff"/> and removes the identifier if its queue is empty.
    /// Must be called while holding <c>_lock</c>.
    /// </summary>
    private void PruneIdentifier(string identifier, DateTime cutoff)
    {
        if (!_requests.TryGetValue(identifier, out var queue))
            return;

        while (queue.TryPeek(out var oldest) && oldest <= cutoff)
            queue.TryDequeue(out _);

        if (queue.IsEmpty)
            _requests.TryRemove(identifier, out _);
    }

    /// <summary>
    /// Evicts every identifier whose timestamps all fall outside <paramref name="window"/>. Runs at most once per
    /// window so idle identifiers do not accumulate. Must be called while holding <c>_lock</c>.
    /// </summary>
    private void SweepExpired(DateTime now, TimeSpan window)
    {
        if (now - _lastSweep < window)
            return;

        _lastSweep = now;
        foreach (var identifier in _requests.Keys)
            PruneIdentifier(identifier, now - window);
    }
}
