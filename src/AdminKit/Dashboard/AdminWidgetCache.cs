using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace AdminKit;

/// <summary>
/// A short-lived cache for the query of a dashboard widget, so that a refresh of the dashboard does
/// not run the same query again. The time is <see cref="AdminDashboardOptions.CacheDuration"/>. The
/// cache is in the memory of the process: a host with many instances runs one query for each
/// instance. The key has the widget ID and the key of the caller, but no admin, so the result must not depend on the admin who asks;
/// put anything else that changes the result (a user type, a period) in the key.
/// </summary>
/// <param name="cache">The memory cache of the host.</param>
/// <param name="options">The AdminKit options.</param>
public sealed class AdminWidgetCache(IMemoryCache cache, IOptions<AdminKitOptions> options)
{
    private const string Prefix = "adminkit.widget:";

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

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
        if (cache.TryGetValue(cacheKey, out Box<T>? hit) && hit is not null)
        {
            return hit.Value;
        }

        var gate = _gates.GetOrAdd(cacheKey, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (cache.TryGetValue(cacheKey, out hit) && hit is not null)
            {
                return hit.Value;
            }

            var value = await load(cancellationToken).ConfigureAwait(false);
            using (var entry = cache.CreateEntry(cacheKey))
            {
                entry.Value = new Box<T>(value);
                entry.Size = 1; // a host with a SizeLimit needs a size on each entry
                entry.AbsoluteExpirationRelativeToNow = options.Value.Dashboard.CacheDuration;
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

    private sealed record Box<T>(T Value);
}
