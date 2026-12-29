namespace AdminKit;

/// <summary>
/// The cache options, <see cref="AdminKitOptions.Cache"/>. By default AdminKit keeps the dashboard
/// widget results (<see cref="AdminWidgetCache"/>) and the names of admin accounts in the memory of
/// each instance. A host with many instances can back these two caches with its
/// <see cref="Microsoft.Extensions.Caching.Distributed.IDistributedCache"/> (Redis, SQL Server, or any
/// other implementation). The permission cache and the session cache are never moved: they are security
/// state and stay in memory, 10 seconds per instance.
/// </summary>
public sealed class AdminCacheOptions
{
    /// <summary>The longest <see cref="KeyPrefix"/> that is allowed.</summary>
    internal const int MaxKeyPrefixLength = 100;

    /// <summary>
    /// <c>true</c> keeps the widget results and the admin names in the
    /// <see cref="Microsoft.Extensions.Caching.Distributed.IDistributedCache"/> of the host, so all
    /// instances share them and an eviction after a rename reaches every instance. The host must
    /// register an <c>IDistributedCache</c> (for example <c>AddStackExchangeRedisCache</c>), or the
    /// start fails. The values are stored as JSON, so the result type of a widget must be
    /// serializable by System.Text.Json. A failing distributed cache never fails a page: a read that
    /// fails is a miss, and a write or an eviction that fails is logged. The default is <c>false</c>
    /// (memory of each instance, no change from earlier versions).
    /// </summary>
    public bool UseDistributedCache { get; set; }

    /// <summary>
    /// The prefix of every key that AdminKit writes to the distributed cache, for example
    /// <c>"example-admin:"</c>. Two hosts that share one Redis must use different prefixes. Required
    /// when <see cref="UseDistributedCache"/> is <c>true</c>: 1 to 100 characters, no white space or
    /// control characters. It has no effect on the memory caches.
    /// </summary>
    public string? KeyPrefix { get; set; }
}
