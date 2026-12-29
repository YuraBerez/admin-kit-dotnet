using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit;

/// <summary>
/// The access of the widget cache and the admin name cache to the host's
/// <see cref="IDistributedCache"/>: the key prefix, JSON values and no failure. A cache that fails
/// is a miss (read) or a log line (write, evict), because a cache only affects speed.
/// </summary>
internal sealed partial class AdminDistributedStore(IDistributedCache cache, string keyPrefix, ILogger logger)
{
    /// <summary>The store when <see cref="AdminCacheOptions.UseDistributedCache"/> is on, else <c>null</c>.</summary>
    public static AdminDistributedStore? Create(IServiceProvider services, string category)
    {
        var options = services.GetRequiredService<IOptions<AdminKitOptions>>().Value.Cache;
        if (!options.UseDistributedCache)
        {
            return null;
        }

        var cache = services.GetService<IDistributedCache>()
            ?? throw new InvalidOperationException("AdminKitOptions.Cache.UseDistributedCache is true, but the host has no IDistributedCache. Register one, for example services.AddStackExchangeRedisCache(...).");
        return new AdminDistributedStore(cache, options.KeyPrefix!, services.GetRequiredService<ILoggerFactory>().CreateLogger(category));
    }

    public string Key(string key) => keyPrefix + key;

    public async Task<(bool Hit, T? Value)> TryGetAsync<T>(string key, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await cache.GetAsync(Key(key), cancellationToken).ConfigureAwait(false);
            if (bytes is null)
            {
                return (false, default);
            }

            var envelope = JsonSerializer.Deserialize<Envelope<T>>(bytes);
            return envelope is null ? (false, default) : (true, envelope.Value);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogReadFailed(logger, ex, key);
            return (false, default);
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope<T>(value));
            await cache.SetAsync(Key(key), bytes, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogWriteFailed(logger, ex, key);
        }
    }

    /// <summary>Removes a key. It is synchronous, because a commit callback is.</summary>
    public void Remove(string key)
    {
        try
        {
            cache.Remove(Key(key));
        }
        catch (Exception ex)
        {
            LogRemoveFailed(logger, ex, key);
        }
    }

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "The distributed cache read of '{Key}' failed; AdminKit treats it as a miss.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string key);

    [LoggerMessage(EventId = 21, Level = LogLevel.Warning, Message = "The distributed cache write of '{Key}' failed; the value is not cached.")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception, string key);

    [LoggerMessage(EventId = 22, Level = LogLevel.Warning, Message = "The distributed cache removal of '{Key}' failed; other instances keep the old value until it expires.")]
    private static partial void LogRemoveFailed(ILogger logger, Exception exception, string key);

    private sealed record Envelope<T>(T Value);
}
