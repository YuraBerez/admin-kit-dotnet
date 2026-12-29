using System.Collections.Concurrent;

namespace AdminKit.Security;

/// <summary>
/// Whether a session row is still active (not revoked, not expired), for <see cref="Lifetime"/>, so
/// the per-request check of the cookie needs no database read each time. A revoke on this instance
/// calls <see cref="Forget"/> after its commit, so it ends the session on the next request here;
/// another instance sees the revoke after at most <see cref="Lifetime"/>. A reader takes
/// <see cref="Generation"/> before it queries and stores its result only when the generation did not
/// change, so a read that started before a revoke cannot put the old answer back.
/// </summary>
internal sealed class AdminSessionCache(TimeProvider time)
{
    /// <summary>How long an answer stays; other instances see a revoke after at most this time.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);

    private const int PruneAbove = 1024;

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly Lock _lock = new();
    private long _generation;

    public long Generation => Interlocked.Read(ref _generation);

    public bool TryGet(Guid sessionId, out bool active)
    {
        if (_entries.TryGetValue(sessionId, out var entry))
        {
            if (entry.ExpiresAt > time.GetUtcNow())
            {
                active = entry.Active;
                return true;
            }

            _entries.TryRemove(new KeyValuePair<Guid, Entry>(sessionId, entry));
        }

        active = false;
        return false;
    }

    /// <summary>Stores an answer that was read in <paramref name="generation"/>; does nothing when the generation moved.</summary>
    public void Store(Guid sessionId, bool active, long generation)
    {
        lock (_lock)
        {
            if (generation != _generation)
            {
                return;
            }

            var now = time.GetUtcNow();
            if (_entries.Count > PruneAbove)
            {
                foreach (var pair in _entries.Where(p => p.Value.ExpiresAt <= now))
                {
                    _entries.TryRemove(pair.Key, out _);
                }
            }

            _entries[sessionId] = new Entry(active, now + Lifetime);
        }
    }

    /// <summary>Drops the answers of these sessions and moves the generation.</summary>
    public void Forget(IEnumerable<Guid> sessionIds)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);
        lock (_lock)
        {
            Interlocked.Increment(ref _generation);
            foreach (var id in sessionIds)
            {
                _entries.TryRemove(id, out _);
            }
        }
    }

    private sealed record Entry(bool Active, DateTimeOffset ExpiresAt);
}
