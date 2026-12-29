using System.Collections.Concurrent;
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

    /// <summary>The longest wait for a read. A slower store counts as a miss, so a slow Redis does not slow a page.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromMilliseconds(250);

    private readonly ConcurrentDictionary<Type, bool> _unsupported = new();

    public string Key(string key) => keyPrefix + key;

    /// <summary>True when a value of this type did not serialize or read back. AdminKit then keeps that type in memory.</summary>
    public bool IsUnsupported(Type type) => _unsupported.ContainsKey(type);

    private void MarkUnsupported(Type type, Exception exception)
    {
        if (_unsupported.TryAdd(type, true))
        {
            LogTypeUnsupported(logger, exception, type.FullName);
        }
    }

    public async Task<(StoreRead Status, T? Value)> TryGetAsync<T>(string key, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReadTimeout);
        byte[]? bytes;
        try
        {
            bytes = await cache.GetAsync(Key(key), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogReadTimedOut(logger, key, (int)ReadTimeout.TotalMilliseconds);
            return (StoreRead.Miss, default);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogReadFailed(logger, ex, key);
            return (StoreRead.Miss, default);
        }

        if (bytes is null)
        {
            return (StoreRead.Miss, default);
        }

        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope<T>>(bytes);
            return envelope is null ? (StoreRead.Miss, default) : (StoreRead.Hit, envelope.Value);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            MarkUnsupported(typeof(T), ex);
            return (StoreRead.Unreadable, default);
        }
    }

    /// <summary>Writes a value. Returns false only when the value does not serialize (the type then stays in memory).</summary>
    public async Task<bool> SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope<T>(value));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            MarkUnsupported(typeof(T), ex);
            return false;
        }

        try
        {
            await cache.SetAsync(Key(key), bytes, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogWriteFailed(logger, ex, key);
        }

        return true;
    }

    /// <summary>Removes a key. A failure is logged, never thrown, so a caller may let the task run without awaiting it.</summary>
    public async Task RemoveAsync(string key)
    {
        try
        {
            using var timeout = new CancellationTokenSource(RemoveTimeout);
            await cache.RemoveAsync(Key(key), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogRemoveFailed(logger, ex, key);
        }
    }

    private static readonly TimeSpan RemoveTimeout = TimeSpan.FromSeconds(5);

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "The distributed cache read of '{Key}' failed; AdminKit treats it as a miss.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string key);

    [LoggerMessage(EventId = 21, Level = LogLevel.Warning, Message = "The distributed cache write of '{Key}' failed; the value is not cached.")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception, string key);

    [LoggerMessage(EventId = 22, Level = LogLevel.Warning, Message = "The distributed cache removal of '{Key}' failed; other instances keep the old value until it expires.")]
    private static partial void LogRemoveFailed(ILogger logger, Exception exception, string key);

    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "The distributed cache read of '{Key}' took longer than {Milliseconds} ms; AdminKit treats it as a miss.")]
    private static partial void LogReadTimedOut(ILogger logger, string key, int milliseconds);

    [LoggerMessage(EventId = 24, Level = LogLevel.Warning, Message = "The type '{Type}' does not round-trip through System.Text.Json, so AdminKit keeps its widget results in memory instead of the distributed cache. Make the type serializable (no object or polymorphic members). This is logged once for each type.")]
    private static partial void LogTypeUnsupported(ILogger logger, Exception exception, string? type);

    private sealed record Envelope<T>(T Value);
}

/// <summary>The result of a read from the shared store.</summary>
internal enum StoreRead
{
    /// <summary>No value, or the store failed or was slow.</summary>
    Miss,

    /// <summary>A value that read back.</summary>
    Hit,

    /// <summary>A value that does not read back as the type.</summary>
    Unreadable,
}
