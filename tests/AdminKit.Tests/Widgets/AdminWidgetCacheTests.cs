using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Widgets;

public sealed class AdminWidgetCacheTests : IDisposable
{
    private readonly MemoryCache _memory = new(new MemoryCacheOptions());

    public void Dispose() => _memory.Dispose();

    private AdminWidgetCache Create(TimeSpan? duration = null)
    {
        var options = new AdminKitOptions { TotpIssuer = "Example Admin" };
        if (duration is { } value)
        {
            options.Dashboard.CacheDuration = value;
        }

        return new AdminWidgetCache(_memory, Options.Create(options));
    }

    [Fact]
    public async Task A_second_call_with_the_same_key_does_not_load_again()
    {
        var cache = Create();
        var loads = 0;
        Task<int> Load(CancellationToken _) => Task.FromResult(++loads);

        Assert.Equal(1, await cache.GetOrAddAsync("w", "k", Load));
        Assert.Equal(1, await cache.GetOrAddAsync("w", "k", Load));
        Assert.Equal(2, await cache.GetOrAddAsync("w", "other", Load));
    }

    [Fact]
    public async Task Two_widgets_with_the_same_key_do_not_share_a_result()
    {
        var cache = Create();

        Assert.Equal(1, await cache.GetOrAddAsync("a.widget", "k", _ => Task.FromResult(1)));
        Assert.Equal(2, await cache.GetOrAddAsync("b.widget", "k", _ => Task.FromResult(2)));
        Assert.Equal(1, await cache.GetOrAddAsync("a.widget", "k", _ => Task.FromResult(9)));
    }

    [Fact]
    public async Task A_host_cache_with_a_size_limit_still_keeps_the_result()
    {
        using var limited = new MemoryCache(new MemoryCacheOptions { SizeLimit = 10 });
        var cache = new AdminWidgetCache(limited, Options.Create(new AdminKitOptions { TotpIssuer = "Example Admin" }));
        var loads = 0;

        Assert.Equal(1, await cache.GetOrAddAsync("w", "k", _ => Task.FromResult(++loads)));
        Assert.Equal(1, await cache.GetOrAddAsync("w", "k", _ => Task.FromResult(++loads)));
    }

    [Fact]
    public async Task Calls_at_the_same_time_wait_for_one_load()
    {
        var cache = Create();
        var loads = 0;
        var release = new TaskCompletionSource();

        async Task<int> Load(CancellationToken _)
        {
            Interlocked.Increment(ref loads);
            await release.Task;
            return 7;
        }

        var calls = Enumerable.Range(0, 5).Select(_ => cache.GetOrAddAsync("w", "k", Load)).ToList();
        release.SetResult();

        Assert.All(await Task.WhenAll(calls), v => Assert.Equal(7, v));
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task A_failed_load_is_not_cached_and_the_next_call_loads_again()
    {
        var cache = Create();
        var loads = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrAddAsync<int>("w", "k", _ => throw new InvalidOperationException("down")));
        Assert.Equal(5, await cache.GetOrAddAsync("w", "k", _ => Task.FromResult(5 + (loads++ * 0))));
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task A_null_result_is_cached()
    {
        var cache = Create();
        var loads = 0;
        Task<string?> Load(CancellationToken _)
        {
            loads++;
            return Task.FromResult<string?>(null);
        }

        Assert.Null(await cache.GetOrAddAsync("w", "k", Load));
        Assert.Null(await cache.GetOrAddAsync("w", "k", Load));
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task The_result_expires_after_the_duration()
    {
        // MemoryCache reads its clock from the options, so a fake clock moves the expiry.
        var clock = new FakeClock();
        using var memory = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        var options = new AdminKitOptions { TotpIssuer = "Example Admin" };
        options.Dashboard.CacheDuration = TimeSpan.FromMinutes(2);
        var cache = new AdminWidgetCache(memory, Options.Create(options));
        var loads = 0;
        Task<int> Load(CancellationToken _) => Task.FromResult(++loads);

        await cache.GetOrAddAsync("w", "k", Load);
        clock.Advance(TimeSpan.FromMinutes(1));
        await cache.GetOrAddAsync("w", "k", Load);
        Assert.Equal(1, loads);

        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(2, await cache.GetOrAddAsync("w", "k", Load));
    }

    [Fact]
    public async Task A_cancelled_wait_throws_and_a_blank_key_or_a_missing_load_is_refused()
    {
        var cache = Create();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetOrAddAsync("w", "k", _ => Task.FromResult(1), cancelled.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.GetOrAddAsync("w", " ", _ => Task.FromResult(1)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.GetOrAddAsync<int>("w", "k", null!));
    }

    private sealed class FakeClock : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => UtcNow += by;
    }
}
