using AdminKit.Actors;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Widgets;

public sealed class AdminDistributedCacheTests : IDisposable
{
    private readonly MemoryCache _memoryA = new(new MemoryCacheOptions());
    private readonly MemoryCache _memoryB = new(new MemoryCacheOptions());

    public void Dispose()
    {
        _memoryA.Dispose();
        _memoryB.Dispose();
    }

    private static MemoryDistributedCache NewShared() => new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

    private static AdminDistributedStore Store(IDistributedCache shared, string prefix = "host-a:") =>
        new(shared, prefix, NullLogger.Instance);

    private static IOptions<AdminKitOptions> Opts() => Options.Create(new AdminKitOptions { TotpIssuer = "Example Admin" });

    private static AdminWidgetCache Widgets(MemoryCache memory, IDistributedCache shared, string prefix = "host-a:") =>
        new(memory, Opts(), Store(shared, prefix));

    public sealed record Sample(string Name, int Count, DateTimeOffset At);

    [Fact]
    public async Task Two_instances_share_a_widget_result_and_the_second_does_not_load()
    {
        var shared = NewShared();
        var one = Widgets(_memoryA, shared);
        var two = Widgets(_memoryB, shared);
        var at = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var loads = 0;

        var first = await one.GetOrAddAsync("w", "k", _ => Task.FromResult(new Sample("a", ++loads, at)));
        var second = await two.GetOrAddAsync("w", "k", _ => Task.FromResult(new Sample("b", ++loads, at)));

        Assert.Equal(1, loads);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task The_distributed_widget_result_is_not_in_the_memory_cache_and_has_the_prefix()
    {
        var shared = NewShared();
        var cache = Widgets(_memoryA, shared, "example-admin:");

        await cache.GetOrAddAsync("w", "k", _ => Task.FromResult(5));

        Assert.NotNull(await shared.GetAsync("example-admin:adminkit.widget:w:k"));
        Assert.Equal(0, _memoryA.Count);
    }

    [Fact]
    public async Task Two_hosts_with_different_prefixes_do_not_share_a_result()
    {
        var shared = NewShared();
        var host1 = Widgets(_memoryA, shared, "one:");
        var host2 = Widgets(_memoryB, shared, "two:");

        Assert.Equal(1, await host1.GetOrAddAsync("w", "k", _ => Task.FromResult(1)));
        Assert.Equal(2, await host2.GetOrAddAsync("w", "k", _ => Task.FromResult(2)));
        Assert.Equal(1, await host1.GetOrAddAsync("w", "k", _ => Task.FromResult(9)));
    }

    [Fact]
    public async Task A_value_that_cannot_be_read_back_is_a_miss_and_loads_again()
    {
        var shared = NewShared();
        await shared.SetAsync("host-a:adminkit.widget:w:k", "not json"u8.ToArray());
        var cache = Widgets(_memoryA, shared);

        Assert.Equal(7, await cache.GetOrAddAsync("w", "k", _ => Task.FromResult(7)));
    }

    [Fact]
    public async Task A_failing_distributed_cache_does_not_fail_the_widget()
    {
        var cache = Widgets(_memoryA, new ThrowingCache());

        Assert.Equal(3, await cache.GetOrAddAsync("w", "k", _ => Task.FromResult(3)));
    }

    [Fact]
    public async Task An_admin_name_set_on_one_instance_shows_on_the_other_and_an_eviction_reaches_it()
    {
        var shared = NewShared();
        using var one = new AdminActorNameCache(Store(shared));
        using var two = new AdminActorNameCache(Store(shared));
        var id = Guid.NewGuid();

        await one.SetAsync(id, "Ada", default);
        Assert.Equal("Ada", await two.TryGetAsync(id, default));

        one.Evict(id);

        Assert.Null(await two.TryGetAsync(id, default));
    }

    [Fact]
    public async Task An_eviction_after_commit_reaches_the_other_instance()
    {
        var shared = NewShared();
        using var one = new AdminActorNameCache(Store(shared));
        using var two = new AdminActorNameCache(Store(shared));
        var id = Guid.NewGuid();
        await two.SetAsync(id, "Ada", default);
        var unit = new AdminKit.Data.AdminUnitOfWork(new AdminKit.Data.AdminKitDataSource(() => new AdminKit.Tests.Data.FakeDataSource()), NullLogger<AdminKit.Data.AdminUnitOfWork>.Instance);

        one.EvictAfterCommit(unit, id);

        Assert.Null(await two.TryGetAsync(id, default));
    }

    [Fact]
    public async Task An_admin_name_with_another_prefix_is_not_visible()
    {
        var shared = NewShared();
        using var one = new AdminActorNameCache(Store(shared, "one:"));
        using var two = new AdminActorNameCache(Store(shared, "two:"));
        var id = Guid.NewGuid();

        await one.SetAsync(id, "Ada", default);

        Assert.Null(await two.TryGetAsync(id, default));
    }

    [Fact]
    public async Task A_failing_distributed_cache_does_not_fail_the_admin_name_cache()
    {
        using var cache = new AdminActorNameCache(Store(new ThrowingCache()));
        var id = Guid.NewGuid();

        await cache.SetAsync(id, "Ada", default);
        cache.Evict(id);

        Assert.Null(await cache.TryGetAsync(id, default));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("example-admin:", true)]
    public void The_validator_requires_a_prefix_only_for_the_distributed_cache(string? prefix, bool valid)
    {
        var options = new AdminKitOptions { TotpIssuer = "Example Admin" };
        options.Cache.UseDistributedCache = true;
        options.Cache.KeyPrefix = prefix;

        var result = new AdminKit.Hosting.AdminKitOptionsValidator().Validate(null, options);

        Assert.Equal(valid, !(result.Failures ?? []).Any(f => f.Contains("Cache.KeyPrefix", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_distributed_cache_is_off_by_default_and_needs_no_prefix()
    {
        var options = new AdminKitOptions { TotpIssuer = "Example Admin" };

        var result = new AdminKit.Hosting.AdminKitOptionsValidator().Validate(null, options);

        Assert.False(options.Cache.UseDistributedCache);
        Assert.DoesNotContain(result.Failures ?? [], f => f.Contains("Cache.KeyPrefix", StringComparison.Ordinal));
    }

    private sealed class ThrowingCache : IDistributedCache
    {
        public byte[]? Get(string key) => throw new InvalidOperationException("down");

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("down");

        public void Refresh(string key) => throw new InvalidOperationException("down");

        public Task RefreshAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("down");

        public void Remove(string key) => throw new InvalidOperationException("down");

        public Task RemoveAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("down");

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new InvalidOperationException("down");

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw new InvalidOperationException("down");
    }
}
