using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace AdminKit;

/// <summary>
/// A short-lived cache for the query of a dashboard widget, so that a refresh of the dashboard does
/// not run the same query again. The time is <see cref="AdminDashboardOptions.CacheDuration"/>. The
/// cache is in the memory of the process by default: a host with many instances runs one query for each
/// instance. With <see cref="AdminCacheOptions.UseDistributedCache"/> the results are in the host's
/// <c>IDistributedCache</c> instead, as JSON, so the result type must be serializable by System.Text.Json
/// and the instances share a result. The key has the widget ID and the key of the caller, but no admin, so the result must not depend on the admin who asks;
/// put anything else that changes the result (a user type, a period) in the key.
/// </summary>
public sealed class AdminWidgetCache
{
    private const string Prefix = "adminkit.widget:";

    private readonly IMemoryCache _cache;
    private readonly IOptions<AdminKitOptions> _options;
    private readonly AdminDistributedStore? _distributed;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    /// <summary>Creates a cache over the memory cache (the default).</summary>
    /// <param name="cache">The memory cache of the host.</param>
    /// <param name="options">The AdminKit options.</param>
    public AdminWidgetCache(IMemoryCache cache, IOptions<AdminKitOptions> options)
        : this(cache, options, null)
    {
    }

    internal AdminWidgetCache(IMemoryCache cache, IOptions<AdminKitOptions> options, AdminDistributedStore? distributed)
    {
        _cache = cache;
        _options = options;
        _distributed = distributed;
    }

    /// <summary>
    /// Returns the cached result for <paramref name="key"/>, or runs <paramref name="load"/> and keeps
    /// its result. Callers with one key wait for one load. A load that throws is not cached, and the
    /// exception goes to the caller.
    /// </summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="widgetId">The ID of the widget. It is part of the cache key, so two widgets never share a result. Not empty.</param>
    /// <param name="key">The cache key of the widget, for example <c>"2026-12"</c>. Not empty.</param>
    /// <param name="load">Loads the result.</param>
    /// <param name="cancellationToken">Cancels the wait and the load of this caller.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentException"><paramref name="widgetId"/> or <paramref name="key"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="load"/> is null.</exception>
    public async Task<T> GetOrAddAsync<T>(string widgetId, string key, Func<CancellationToken, Task<T>> load, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(widgetId);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(load);
        var cacheKey = $"{Prefix}{widgetId}:{key}";
        if (await TryGetAsync<T>(cacheKey, cancellationToken).ConfigureAwait(false) is { } hit)
        {
            return hit.Value;
        }

        var gate = _gates.GetOrAdd(cacheKey, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await TryGetAsync<T>(cacheKey, cancellationToken).ConfigureAwait(false) is { } again)
            {
                return again.Value;
            }

            var value = await load(cancellationToken).ConfigureAwait(false);
            var duration = _options.Value.Dashboard.CacheDuration;
            if (_distributed is not null)
            {
                await _distributed.SetAsync(cacheKey, value, duration, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                using var entry = _cache.CreateEntry(cacheKey);
                entry.Value = new Box<T>(value);
                entry.Size = 1; // a host with a SizeLimit needs a size on each entry
                entry.AbsoluteExpirationRelativeToNow = duration;
            }

            return value;
        }
        finally
        {
            gate.Release();
            if (gate.CurrentCount == 1 && gate.Wait(0, CancellationToken.None))
            {
                // Nobody waits: remove the gate, so the dictionary does not grow with each key.
                _gates.TryRemove(new KeyValuePair<string, SemaphoreSlim>(cacheKey, gate));
                gate.Release();
            }
        }
    }

    private async Task<Box<T>?> TryGetAsync<T>(string cacheKey, CancellationToken cancellationToken)
    {
        if (_distributed is not null)
        {
            var (hit, value) = await _distributed.TryGetAsync<T>(cacheKey, cancellationToken).ConfigureAwait(false);
            return hit ? new Box<T>(value!) : null;
        }

        return _cache.TryGetValue(cacheKey, out Box<T>? box) ? box : null;
    }

    private sealed record Box<T>(T Value);
}
