using AdminKit.Actors;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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

    private async Task<T> RoundTripAsync<T>(T value)
    {
        var shared = NewShared();
        var one = Widgets(_memoryA, shared);
        var two = Widgets(_memoryB, shared);
        var loads = 0;

        await one.GetOrAddAsync("w", "k", _ => Task.FromResult(value));
        var read = await two.GetOrAddAsync("w", "k", _ => { loads++; return Task.FromResult(value); });

        Assert.Equal(0, loads); // it came from the shared cache, not from a second load
        return read;
    }

    [Fact]
    public async Task The_new_users_stats_round_trip_exactly()
    {
        var stats = new AdminKit.Users.AdminNewUsersStats(1, 2, 3, 4, 5, 6, 7, 8, 9, [new AdminDayCount(new DateOnly(2026, 12, 1), 4), new AdminDayCount(new DateOnly(2026, 12, 2), 0)]);

        var read = await RoundTripAsync(stats);

        Assert.Equal(stats with { PerDay = [] }, read with { PerDay = [] });
        Assert.Equal(stats.PerDay, read.PerDay);
    }

    [Fact]
    public async Task The_active_users_stats_round_trip_exactly()
    {
        var stats = new AdminKit.Users.AdminActiveUsersStats(1, 2, 3);

        Assert.Equal(stats, await RoundTripAsync(stats));
        Assert.Equal(5L, await RoundTripAsync(5L));
    }

    [Fact]
    public async Task The_health_snapshot_round_trips_exactly()
    {
        var snapshot = new AdminHealthSnapshot(
            Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded,
            TimeSpan.FromMilliseconds(1234.5),
            [
                new AdminHealthEntry("db", Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, TimeSpan.FromMilliseconds(3), null),
                new AdminHealthEntry("redis", Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, TimeSpan.FromSeconds(2), "slow"),
            ]);

        var read = await RoundTripAsync(snapshot);

        Assert.Equal(snapshot.Status, read.Status);
        Assert.Equal(snapshot.Duration, read.Duration);
        Assert.Equal(snapshot.Entries, read.Entries);
    }

    [Fact]
    public async Task The_admin_name_round_trips_exactly()
    {
        var shared = NewShared();
        using var one = new AdminActorNameCache(Store(shared));
        using var two = new AdminActorNameCache(Store(shared));
        var id = Guid.NewGuid();

        await one.SetAsync(id, "Ада Лавлейс \"A\" <b>", default);

        Assert.Equal("Ада Лавлейс \"A\" <b>", await two.TryGetAsync(id, default));
    }

    [Fact]
    public async Task The_latest_users_stay_in_memory_with_their_typed_values_and_never_reach_the_shared_cache()
    {
        var shared = NewShared();
        var one = Widgets(_memoryA, shared);
        var two = Widgets(_memoryB, shared);
        var created = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        IReadOnlyList<AdminUserSummary> rows =
        [
            new AdminUserSummary { Id = "1", DisplayName = "Ada", Email = "ada@example.com", CreatedAt = created, Values = new Dictionary<string, object?> { ["age"] = 36, ["vip"] = true, ["note"] = null } },
        ];
        var loads = 0;

        var first = await one.GetOrAddLocalAsync("w", "latest", _ => { loads++; return Task.FromResult(rows); });
        var again = await one.GetOrAddLocalAsync("w", "latest", _ => { loads++; return Task.FromResult(rows); });
        await two.GetOrAddLocalAsync("w", "latest", _ => { loads++; return Task.FromResult(rows); });

        Assert.Equal(2, loads); // once for each instance: it is not shared
        Assert.Same(first, again);
        Assert.IsType<int>(first[0].Values["age"]);
        Assert.Equal(true, first[0].Values["vip"]);
        Assert.Null(await shared.GetAsync("host-a:adminkit.widget:w:latest"));
    }

    [Fact]
    public async Task The_latest_users_reader_keeps_the_rows_out_of_the_shared_cache()
    {
        var shared = NewShared();
        await using var kit = new AdminKit.Tests.Users.UserTestKit().AllowRead("customer");
        kit.Data.Users.Add(new AdminKit.TestModule.FakeUser("customer", "u1", "Ada", CreatedAt: kit.Time.GetUtcNow().AddHours(-1)));
        var sp = kit.Circuit.ServiceProvider;
        var reader = new AdminKit.Users.AdminUserStatsReader(
            sp.GetRequiredService<AdminKit.Users.IAdminUserService>(),
            Widgets(_memoryA, shared),
            sp.GetRequiredService<AdminDashboardTimeZone>(),
            kit.Authorization,
            kit.Time,
            NullLogger<AdminKit.Users.AdminUserStatsReader>.Instance);

        var latest = await reader.LatestAsync("users.customer.latest", kit.Type("customer"));
        await reader.NewAsync("users.customer.new", kit.Type("customer"));

        Assert.Equal("Ada", latest[0].DisplayName);
        Assert.Null(await shared.GetAsync("host-a:adminkit.widget:users.customer.latest:customer:latest"));
        Assert.NotNull(await shared.GetAsync("host-a:adminkit.widget:users.customer.new:customer:new"));
    }

    [Fact]
    public async Task A_host_type_that_does_not_read_back_is_logged_once_and_then_kept_in_memory()
    {
        var shared = NewShared();
        var logs = new CountingLogger();
        var cache = new AdminWidgetCache(_memoryA, Opts(), new AdminDistributedStore(shared, "host-a:", logs));
        var loads = 0;

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal("a", (await cache.GetOrAddAsync("w", "k", _ => { loads++; return Task.FromResult(new Unreadable("a")); })).Name);
        }

        Assert.Equal(2, loads); // one load that wrote, one after the failed read; then the memory cache serves
        Assert.Equal(1, logs.Warnings);
    }

    [Fact]
    public async Task A_host_type_that_does_not_serialize_is_kept_in_memory_without_a_warning_storm()
    {
        var logs = new CountingLogger();
        var cache = new AdminWidgetCache(_memoryA, Opts(), new AdminDistributedStore(NewShared(), "host-a:", logs));
        var loads = 0;

        for (var i = 0; i < 3; i++)
        {
            await cache.GetOrAddAsync("w", "k", _ => { loads++; return Task.FromResult(new Unserializable()); });
        }

        Assert.Equal(1, loads);
        Assert.Equal(1, logs.Warnings);
    }

    [Fact]
    public async Task A_slow_distributed_read_is_a_miss()
    {
        var store = new AdminDistributedStore(new SlowCache(), "host-a:", NullLogger.Instance) { ReadTimeout = TimeSpan.FromMilliseconds(50) };
        var cache = new AdminWidgetCache(_memoryA, Opts(), store);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var value = await cache.GetOrAddAsync("w", "k", _ => Task.FromResult(11));

        Assert.Equal(11, value);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_cancelled_caller_still_gets_the_cancellation()
    {
        var store = new AdminDistributedStore(new SlowCache(), "host-a:", NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.TryGetAsync<int>("k", cts.Token));
    }

    private sealed class Unreadable(string name)
    {
        public string Name { get; } = name;

        // Serializes as an empty object, but System.Text.Json cannot build an interface on the read.
        public IDisposable Thing { get; init; } = new MemoryStream();
    }

    private sealed class Unserializable
    {
        // System.Text.Json does not support delegates.
        public Action Callback { get; init; } = static () => { };
    }

    private sealed class CountingLogger : ILogger
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
            }
        }
    }

    private sealed class SlowCache : IDistributedCache
    {
        public byte[]? Get(string key) => throw new NotSupportedException();

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return null;
        }

        public void Refresh(string key) { }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key) { }

        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Task.CompletedTask;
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
