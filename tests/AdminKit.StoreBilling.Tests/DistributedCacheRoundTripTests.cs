using AdminKit.Components;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>With the distributed cache on, each result type of the billing widgets reads back equal (docs/dashboard.md, JSON contract).</summary>
public sealed class DistributedCacheRoundTripTests : IDisposable
{
    private readonly MemoryCache _memoryA = new(new MemoryCacheOptions());
    private readonly MemoryCache _memoryB = new(new MemoryCacheOptions());

    public void Dispose()
    {
        _memoryA.Dispose();
        _memoryB.Dispose();
    }

    private async Task<T> RoundTripAsync<T>(T value)
    {
        var shared = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var options = Options.Create(new AdminKitOptions { TotpIssuer = "Example Admin" });
        var one = new AdminWidgetCache(_memoryA, options, new AdminDistributedStore(shared, "p:", NullLogger.Instance));
        var two = new AdminWidgetCache(_memoryB, options, new AdminDistributedStore(shared, "p:", NullLogger.Instance));
        var loads = 0;

        await one.GetOrAddAsync("w", "k", _ => Task.FromResult(value));
        var read = await two.GetOrAddAsync("w", "k", _ => { loads++; return Task.FromResult(value); });

        Assert.Equal(0, loads);
        return read;
    }

    [Fact]
    public async Task The_active_stats_round_trip()
    {
        var stats = new BillingActiveStats(
            12,
            new Dictionary<Store, int> { [Store.GooglePlay] = 3, [Store.AppStore] = 9 },
            [new AdminTrendPoint(new DateOnly(2026, 12, 1), 10m), new AdminTrendPoint(new DateOnly(2026, 12, 2), 12.5m)]);

        var read = await RoundTripAsync(stats);

        Assert.Equal(stats.Subjects, read.Subjects);
        Assert.Equal(stats.ByStore.OrderBy(p => p.Key), read.ByStore.OrderBy(p => p.Key));
        Assert.Equal(stats.Trend.Select(p => (p.Date, p.Value)), read.Trend.Select(p => (p.Date, p.Value)));
    }

    [Fact]
    public async Task The_movement_trial_and_dead_letter_stats_round_trip()
    {
        var a = FakeStatistics.Stats(1, 2, 3, 4, 5, 6, 7);
        var b = FakeStatistics.Stats(7, 6, 5, 4, 3, 2, 1);
        var movement = new BillingMovementStats(a, b, a, b, a, b, a, b);
        var trial = new BillingTrialStats(a, b);
        var letters = new BillingDeadLetterCount(41, false);

        Assert.Equal(movement, await RoundTripAsync(movement));
        Assert.Equal(trial, await RoundTripAsync(trial));
        Assert.Equal(letters, await RoundTripAsync(letters));
    }
}
