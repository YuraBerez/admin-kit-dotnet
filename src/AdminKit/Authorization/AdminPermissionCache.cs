using System.Collections.Concurrent;
using AdminKit.Data;

namespace AdminKit.Authorization;

/// <summary>
/// The permission sets of admins for views (router, menu, <c>AdminAuthorizeView</c>, endpoint
/// authorization), for <see cref="Lifetime"/>. Writes never use it: inside a unit of work the
/// evaluator reads the database. A reader takes <see cref="Generation"/> before it queries and
/// stores its result only when the generation did not change, so a read that started before a role
/// change cannot put the old set back.
/// </summary>
internal sealed class AdminPermissionCache(TimeProvider time)
{
    /// <summary>How long a set stays; other instances see a role change after at most this time.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly Lock _lock = new();
    private long _generation;

    public long Generation => Interlocked.Read(ref _generation);

    public bool TryGet(Guid adminId, out IReadOnlySet<string> permissions)
    {
        if (_entries.TryGetValue(adminId, out var entry))
        {
            if (entry.ExpiresAt > time.GetUtcNow())
            {
                permissions = entry.Permissions;
                return true;
            }

            _entries.TryRemove(new KeyValuePair<Guid, Entry>(adminId, entry));
        }

        permissions = EmptySet;
        return false;
    }

    /// <summary>Stores a set that was read in <paramref name="generation"/>; does nothing when the generation moved.</summary>
    public void Store(Guid adminId, IReadOnlySet<string> permissions, long generation)
    {
        lock (_lock)
        {
            if (generation == _generation)
            {
                _entries[adminId] = new Entry(permissions, time.GetUtcNow() + Lifetime);
            }
        }
    }

    /// <summary>Clears every set and moves the generation.</summary>
    public void Invalidate()
    {
        lock (_lock)
        {
            Interlocked.Increment(ref _generation);
            _entries.Clear();
        }
    }

    /// <summary>
    /// Clears the cache after the commit of the current unit of work, or now when no unit is active.
    /// A rollback leaves the cache as it is.
    /// </summary>
    public void InvalidateAfterCommit(AdminUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        if (unitOfWork.Current is { } unit)
        {
            unit.OnCommitted(Invalidate);
        }
        else
        {
            Invalidate();
        }
    }

    internal static IReadOnlySet<string> EmptySet { get; } = new HashSet<string>(StringComparer.Ordinal);

    private sealed record Entry(IReadOnlySet<string> Permissions, DateTimeOffset ExpiresAt);
}
