using AdminKit.Data;
using Microsoft.Extensions.Caching.Memory;

namespace AdminKit.Actors;

/// <summary>
/// The names of admin accounts, 60 seconds, at most 1,000 entries, in a cache of its own. Only admin
/// account names go in: they do not depend on the caller. A user name is never cached, because it shows
/// only to a caller who may read that user type. "Not found" is not cached. An instance evicts a name
/// after the commit of a rename or a deactivation. In memory, the other instances keep the old name for the TTL; with the distributed cache (<see cref="AdminCacheOptions.UseDistributedCache"/>) the eviction reaches all instances.
/// </summary>
internal sealed class AdminActorNameCache : IDisposable
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    public const int MaxEntries = 1000;

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = MaxEntries });
    private readonly AdminDistributedStore? _distributed;

    public AdminActorNameCache()
        : this(null)
    {
    }

    /// <param name="distributed">The shared store when the host opts in; the names then are not in this process.</param>
    public AdminActorNameCache(AdminDistributedStore? distributed) => _distributed = distributed;

    public static string Key(Guid adminId) => "adminkit:actor:admin:" + adminId.ToString("D");

    public async Task<string?> TryGetAsync(Guid adminId, CancellationToken cancellationToken)
    {
        if (_distributed is not null)
        {
            var (status, value) = await _distributed.TryGetAsync<string>(Key(adminId), cancellationToken).ConfigureAwait(false);
            return status == StoreRead.Hit ? value : null;
        }

        return _cache.TryGetValue(Key(adminId), out string? name) ? name : null;
    }

    public async Task SetAsync(Guid adminId, string name, CancellationToken cancellationToken)
    {
        if (_distributed is not null)
        {
            await _distributed.SetAsync(Key(adminId), name, Ttl, cancellationToken).ConfigureAwait(false);
            return;
        }

        _cache.Set(Key(adminId), name, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = Ttl });
    }

    public void Evict(Guid adminId)
    {
        _cache.Remove(Key(adminId));
        if (_distributed is not null)
        {
            // The store logs a failure and never throws, so the removal may run on without a wait: a commit callback is synchronous.
            _ = _distributed.RemoveAsync(Key(adminId));
        }
    }

    /// <summary>Evicts after the commit of the current unit of work, or now when no unit is active. A rollback keeps the name.</summary>
    public void EvictAfterCommit(AdminUnitOfWork unitOfWork, Guid adminId)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        if (unitOfWork.Current is { } unit)
        {
            unit.OnCommitted(() => Evict(adminId));
        }
        else
        {
            Evict(adminId);
        }
    }

    public void Dispose() => _cache.Dispose();
}
