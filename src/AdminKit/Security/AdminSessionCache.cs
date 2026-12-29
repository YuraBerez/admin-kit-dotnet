using System.Collections.Concurrent;

namespace AdminKit.Security;

/// <summary>
/// Whether a session row of an admin is still active (not revoked, not expired), for <see cref="Lifetime"/>, so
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

    private readonly ConcurrentDictionary<Key, Entry> _entries = new();
    private readonly Lock _lock = new();
    private long _generation;

    public long Generation => Interlocked.Read(ref _generation);

    public bool TryGet(Guid sessionId, Guid adminId, out bool active)
    {
        var key = new Key(sessionId, adminId);
        if (_entries.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresAt > time.GetUtcNow())
            {
                active = entry.Active;
                return true;
            }

            _entries.TryRemove(new KeyValuePair<Key, Entry>(key, entry));
        }

        active = false;
        return false;
    }

    /// <summary>Stores an answer that was read in <paramref name="generation"/>; does nothing when the generation moved.</summary>
    public void Store(Guid sessionId, Guid adminId, bool active, long generation)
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

            _entries[new Key(sessionId, adminId)] = new Entry(active, now + Lifetime);
        }
    }

    /// <summary>Drops the answers of these sessions and moves the generation.</summary>
    public void Forget(IEnumerable<Guid> sessionIds)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);
        lock (_lock)
        {
            Interlocked.Increment(ref _generation);
            var ids = sessionIds.ToHashSet();
            foreach (var key in _entries.Keys.Where(k => ids.Contains(k.SessionId)))
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    // The answer belongs to the pair: a session ID with another admin's ID is a different, separate answer.
    private readonly record struct Key(Guid SessionId, Guid AdminId);

    private sealed record Entry(bool Active, DateTimeOffset ExpiresAt);
}
