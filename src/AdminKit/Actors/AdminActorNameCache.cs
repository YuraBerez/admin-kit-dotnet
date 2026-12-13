using AdminKit.Data;
using Microsoft.Extensions.Caching.Memory;

namespace AdminKit.Actors;

/// <summary>
/// The names of admin accounts, 60 seconds, at most 1,000 entries, in a cache of its own. Only admin
/// account names go in: they do not depend on the caller. A user name is never cached, because it shows
/// only to a caller who may read that user type. "Not found" is not cached. An instance evicts a name
/// after the commit of a rename or a deactivation; the other instances keep the old name for the TTL.
/// </summary>
internal sealed class AdminActorNameCache : IDisposable
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    public const int MaxEntries = 1000;

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = MaxEntries });

    public static string Key(Guid adminId) => "adminkit:actor:admin:" + adminId.ToString("D");

    public bool TryGet(Guid adminId, out string? name) => _cache.TryGetValue(Key(adminId), out name);

    public void Set(Guid adminId, string name) =>
        _cache.Set(Key(adminId), name, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = Ttl });

    public void Evict(Guid adminId) => _cache.Remove(Key(adminId));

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
