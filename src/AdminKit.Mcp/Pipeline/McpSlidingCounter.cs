using System.Collections.Concurrent;

namespace AdminKit.Mcp.Pipeline;

/// <summary>The helpers of <see cref="McpSlidingCounter{TKey}"/>.</summary>
internal static class McpSlidingCounter
{
    /// <summary>A wait in whole seconds, rounded up, at least 1 (the <c>Retry-After</c> rule).</summary>
    public static int Seconds(TimeSpan wait) => Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
}

/// <summary>The result of <c>McpSlidingCounter&lt;TKey&gt;.TryReserve</c>.</summary>
/// <param name="Entry">The entry that holds the reservation (settle on it), or null when refused.</param>
/// <param name="Left">The permits that are left now (refused only): <c>max(0, limit - used)</c>.</param>
/// <param name="RetryAfter">The time until the reservation can pass (refused only).</param>
/// <param name="Granted">The reserved permits (passed only).</param>
internal readonly record struct McpReservation(McpCounterEntry? Entry, int Left, TimeSpan RetryAfter, int Granted = 0)
{
    public bool Ok => Entry is not null;
}

/// <summary>
/// One key of a sliding counter: a ring of <c>W + 1</c> buckets and a pending count, under the lock of the
/// entry. <see cref="Removed"/> is set under the lock when the cleanup removes the key; a taker that sees it
/// looks the key up again, so no take counts on an orphan entry.
/// </summary>
internal sealed class McpCounterEntry
{
    private readonly long[] _numbers;
    private readonly int[] _counts;

    public McpCounterEntry(int size)
    {
        _numbers = new long[size];
        _counts = new int[size];
        Array.Fill(_numbers, long.MinValue);
    }

    public int Pending { get; set; }

    public bool Removed { get; set; }

    public int Size => _numbers.Length;

    public void Add(long bucket, int n)
    {
        var slot = (int)(bucket % Size);
        if (_numbers[slot] != bucket)
        {
            _numbers[slot] = bucket;
            _counts[slot] = 0;
        }

        _counts[slot] += n;
    }

    /// <summary>The sum of the buckets <c>current - W</c> to <c>current</c> (the W + 1 buckets of the ring).</summary>
    public int Sum(long current)
    {
        var sum = 0;
        for (var i = 0; i < Size; i++)
        {
            if (_numbers[i] > current - Size && _numbers[i] <= current)
            {
                sum += _counts[i];
            }
        }

        return sum;
    }

    /// <summary>
    /// The bucket number whose exit from the window frees at least <paramref name="excess"/> permits, walking from
    /// the oldest bucket; null when the buckets do not hold so many.
    /// </summary>
    public long? FreeingBucket(long current, int excess)
    {
        var live = new List<(long Number, int Count)>(Size);
        for (var i = 0; i < Size; i++)
        {
            if (_numbers[i] > current - Size && _numbers[i] <= current && _counts[i] > 0)
            {
                live.Add((_numbers[i], _counts[i]));
            }
        }

        live.Sort((a, b) => a.Number.CompareTo(b.Number));
        var freed = 0;
        foreach (var (number, count) in live)
        {
            freed += count;
            if (freed >= excess)
            {
                return number;
            }
        }

        return null;
    }
}

/// <summary>
/// A sliding-window counter for each key (the call limit, the write limit and the row budget): a window of
/// <c>W</c> buckets is the sum of <c>W + 1</c> buckets, so any interval shorter than the window holds at most
/// the limit (no 2× burst at a bucket edge). The wait of a refusal comes from the same rule: the time when the
/// oldest buckets that free enough permits leave the ring.
/// </summary>
/// <typeparam name="TKey">The key.</typeparam>
internal sealed class McpSlidingCounter<TKey>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, McpCounterEntry> _entries = new();
    private readonly TimeProvider _time;
    private readonly long _width;
    private readonly int _size;

    /// <param name="time">The clock.</param>
    /// <param name="bucket">The width of one bucket.</param>
    /// <param name="windowBuckets">W: the buckets of the window (the ring has W + 1).</param>
    public McpSlidingCounter(TimeProvider time, TimeSpan bucket, int windowBuckets)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(bucket, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(windowBuckets, 1);
        _time = time;
        _width = bucket.Ticks;
        _size = windowBuckets + 1;
    }

    /// <summary>The number of keys.</summary>
    public int Count => _entries.Count;

    /// <summary>Takes <paramref name="n"/> permits of <paramref name="limit"/> for the key, or gives the wait.</summary>
    public bool TryTake(TKey key, int limit, int n, out TimeSpan retryAfter)
    {
        while (true)
        {
            var entry = _entries.GetOrAdd(key, _ => new McpCounterEntry(_size));
            lock (entry)
            {
                if (entry.Removed)
                {
                    continue;
                }

                var now = _time.GetUtcNow().UtcTicks;
                var current = now / _width;
                var used = entry.Sum(current);
                if (used + n <= limit)
                {
                    entry.Add(current, n);
                    retryAfter = TimeSpan.Zero;
                    return true;
                }

                retryAfter = Wait(entry, current, now, used + n - limit);
                return false;
            }
        }
    }

    /// <summary>
    /// Reserves <paramref name="n"/> permits as pending (the buckets and the pending count must leave room). When
    /// the buckets alone leave room and only the pending count blocks, the wait is <paramref name="pendingDelay"/>.
    /// </summary>
    public McpReservation TryReserve(TKey key, int limit, int n, TimeSpan pendingDelay) => TryReserve(key, limit, n, n, pendingDelay);

    /// <summary>
    /// Reserves <c>min(max, limit - used)</c> permits as pending when at least <paramref name="min"/> are left (the
    /// reservation of a partial fit). A refusal is the one of <paramref name="min"/> permits. <see cref="McpReservation.Granted"/>
    /// is the reserved count.
    /// </summary>
    public McpReservation TryReserve(TKey key, int limit, int min, int max, TimeSpan pendingDelay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(min, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, min);
        var n = min;
        while (true)
        {
            var entry = _entries.GetOrAdd(key, _ => new McpCounterEntry(_size));
            lock (entry)
            {
                if (entry.Removed)
                {
                    continue;
                }

                var now = _time.GetUtcNow().UtcTicks;
                var current = now / _width;
                var buckets = entry.Sum(current);
                var used = buckets + entry.Pending;
                if (used + n <= limit)
                {
                    var granted = Math.Min(max, limit - used);
                    entry.Pending += granted;
                    return new McpReservation(entry, 0, TimeSpan.Zero, granted);
                }

                var left = Math.Max(0, limit - used);
                var wait = buckets + n <= limit ? pendingDelay : Wait(entry, current, now, buckets + n - limit);
                return new McpReservation(null, left, wait);
            }
        }
    }

    /// <summary>Ends a reservation: the pending count drops by <paramref name="reserved"/>, the current bucket gets <paramref name="used"/>.</summary>
    public void Settle(McpCounterEntry entry, int reserved, int used)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (entry)
        {
            entry.Pending -= reserved;
            if (used > 0)
            {
                entry.Add(_time.GetUtcNow().UtcTicks / _width, used);
            }
        }
    }

    /// <summary>The permits in the window of the key, the pending ones too.</summary>
    public int Used(TKey key)
    {
        if (!_entries.TryGetValue(key, out var entry))
        {
            return 0;
        }

        lock (entry)
        {
            return entry.Sum(_time.GetUtcNow().UtcTicks / _width) + entry.Pending;
        }
    }

    /// <summary>Removes the keys with an empty window and no pending permit. The entry is marked removed under its lock.</summary>
    public void Cleanup()
    {
        var current = _time.GetUtcNow().UtcTicks / _width;
        foreach (var pair in _entries)
        {
            lock (pair.Value)
            {
                if (pair.Value.Pending == 0 && pair.Value.Sum(current) == 0)
                {
                    pair.Value.Removed = true;
                    _entries.TryRemove(pair);
                }
            }
        }
    }

    // A bucket b leaves the ring at the start of bucket b + W + 1.
    private TimeSpan Wait(McpCounterEntry entry, long current, long now, int excess)
    {
        var bucket = entry.FreeingBucket(current, excess) ?? current;
        var leaves = (bucket + _size) * _width;
        return TimeSpan.FromTicks(Math.Max(1, leaves - now));
    }
}
