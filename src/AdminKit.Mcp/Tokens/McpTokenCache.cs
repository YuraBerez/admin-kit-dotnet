using System.Collections.Concurrent;

namespace AdminKit.Mcp.Tokens;

/// <summary>
/// The state of a found token row and of its admin, as one query read it. It holds the hash of the
/// token for the fixed-time compare, never the token text.
/// </summary>
internal sealed record McpTokenState(
    Guid Id,
    Guid AdminId,
    string AdminName,
    string Prefix,
    byte[] Hash,
    string TokenStamp,
    bool ReadOnly,
    DateTimeOffset? MfaUntil,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt,
    string? AdminTokenStamp,
    bool AdminActive,
    string Name = "");

/// <summary>The token state of the request that the authenticator signed in (scoped), for <c>whoami</c>.</summary>
internal sealed class McpTokenRequestState
{
    public McpTokenState? State { get; set; }
}

/// <summary>
/// The state of known tokens for <see cref="Lifetime"/>, as <c>AdminSessionCache</c> does for sessions:
/// the key is the token hash (in memory only, never logged), and only rows that the query found are
/// kept, so unknown tokens cannot grow it (at most 10 usable tokens for each admin). A revoke on this
/// instance calls <see cref="Forget"/> after its commit. A reader takes <see cref="Generation"/> before
/// it queries and stores only when the generation did not move, so a read that started before a revoke
/// cannot put the old state back. Another instance, and a stamp change of the core services, take
/// effect after at most <see cref="Lifetime"/>; writes and reveals re-check the database.
/// </summary>
internal sealed class McpTokenCache(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);

    private const int PruneAbove = 1024;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private long _generation;

    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>The number of entries (for tests).</summary>
    public int Count => _entries.Count;

    public bool TryGet(byte[] hash, out McpTokenState state)
    {
        var key = Key(hash);
        if (_entries.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresAt > time.GetUtcNow())
            {
                state = entry.State;
                return true;
            }

            _entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
        }

        state = null!;
        return false;
    }

    /// <summary>Stores a state that was read in <paramref name="generation"/>; does nothing when the generation moved.</summary>
    public void Store(McpTokenState state, long generation)
    {
        ArgumentNullException.ThrowIfNull(state);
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

            _entries[Key(state.Hash)] = new Entry(state, now + Lifetime);
        }
    }

    /// <summary>Keeps the new last use of a cached token, so the next request does not write it again.</summary>
    public void Touched(McpTokenState state, DateTimeOffset lastUsedAt)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_lock)
        {
            var key = Key(state.Hash);
            if (_entries.TryGetValue(key, out var entry) && entry.State.Id == state.Id)
            {
                _entries[key] = entry with { State = entry.State with { LastUsedAt = lastUsedAt } };
            }
        }
    }

    /// <summary>Drops the state of these tokens and moves the generation.</summary>
    public void Forget(params Guid[] tokenIds)
    {
        ArgumentNullException.ThrowIfNull(tokenIds);
        lock (_lock)
        {
            Interlocked.Increment(ref _generation);
            foreach (var pair in _entries.Where(p => tokenIds.Contains(p.Value.State.Id)))
            {
                _entries.TryRemove(pair.Key, out _);
            }
        }
    }

    private static string Key(byte[] hash) => Convert.ToBase64String(hash);

    private sealed record Entry(McpTokenState State, DateTimeOffset ExpiresAt);
}
