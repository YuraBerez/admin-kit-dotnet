using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>The reads of <see cref="BillingService"/>: permission first, child scope and timeout per call, errors (plan sections 7 and 9).</summary>
public sealed class BillingServiceTests : IAsyncDisposable
{
    private readonly FakeCatalogSource _source = new();
    private readonly FakeAuthorization _access = new("billing.read");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly ListLogger<BillingService> _logger = new();
    private ServiceProvider? _provider;

    [Fact]
    public async Task GetCatalogAsync_returns_the_catalog_of_the_provider()
    {
        var view = await Service().GetCatalogAsync(CancellationToken.None);

        Assert.Equal("v-7", view.Catalog.Version);
        Assert.Equal(3, view.Catalog.Products.Count);
        Assert.Equal(["billing.read"], _access.Checks);
    }

    [Fact]
    public async Task The_catalog_is_editable_only_with_a_catalog_store()
    {
        Assert.False((await Service().GetCatalogAsync(CancellationToken.None)).Editable);
        Assert.True((await Service(catalogStore: true).GetCatalogAsync(CancellationToken.None)).Editable);
    }

    [Fact]
    public async Task Without_billing_read_the_SDK_is_not_called()
    {
        _access.Granted.Clear();

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => Service().GetCatalogAsync(CancellationToken.None));

        Assert.Equal("billing.read", ex.Permission);
        Assert.Empty(_source.Calls);
    }

    [Fact]
    public async Task Every_call_runs_in_its_own_child_scope_that_is_disposed_after_the_call()
    {
        var service = Service();

        await service.GetCatalogAsync(CancellationToken.None);
        await service.GetCatalogAsync(CancellationToken.None);

        Assert.Equal([1, 2], _source.Calls);
        Assert.Equal([1, 2], _source.Disposed);
    }

    [Fact]
    public async Task A_call_that_does_not_answer_in_the_timeout_fails_as_a_timeout()
    {
        var never = new TaskCompletionSource<EntitlementCatalog>();
        _source.Read = _ => never.Task;
        var call = Service(timeout: TimeSpan.FromSeconds(5)).GetCatalogAsync(CancellationToken.None);

        _time.Advance(TimeSpan.FromSeconds(4));
        Assert.False(call.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));

        var ex = await Assert.ThrowsAsync<BillingException>(() => call);
        Assert.True(ex.TimedOut);
        Assert.Equal("catalog.read", ex.Operation);
        Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("did not answer catalog.read in 00:00:05", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_scope_of_a_timed_out_call_is_disposed_when_the_call_ends()
    {
        var late = new TaskCompletionSource<EntitlementCatalog>();
        _source.Read = _ => late.Task;
        var call = Service(timeout: TimeSpan.FromSeconds(1)).GetCatalogAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<BillingException>(() => call);
        Assert.Empty(_source.Disposed);

        late.SetResult(BillingTestKit.Catalog());

        await WaitUntilAsync(() => _source.Disposed.Count == 1);
    }

    [Fact]
    public async Task A_failing_call_is_logged_with_the_operation_and_fails_as_an_error()
    {
        var failure = new InvalidOperationException("The stored catalog cannot be read.");
        _source.Read = _ => Task.FromException<EntitlementCatalog>(failure);

        var ex = await Assert.ThrowsAsync<BillingException>(() => Service().GetCatalogAsync(CancellationToken.None));

        Assert.False(ex.TimedOut);
        Assert.Same(failure, ex.InnerException);
        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("catalog.read", entry.Message, StringComparison.Ordinal);
        Assert.Same(failure, entry.Exception);
        Assert.Equal([1], _source.Disposed);
    }

    [Fact]
    public async Task A_cancellation_of_the_caller_is_not_an_error()
    {
        using var cancel = new CancellationTokenSource();
        var never = new TaskCompletionSource<EntitlementCatalog>();
        _source.Read = _ => never.Task;
        var call = Service().GetCatalogAsync(cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Empty(_logger.Entries);
    }

    [Fact]
    public async Task The_SDK_gets_a_token_that_the_timeout_cancels()
    {
        CancellationToken seen = default;
        _source.Read = ct =>
        {
            seen = ct;
            return Task.FromResult(BillingTestKit.Catalog());
        };

        await Service().GetCatalogAsync(CancellationToken.None);

        Assert.True(seen.CanBeCanceled);
    }

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    private BillingService Service(TimeSpan? timeout = null, bool catalogStore = false)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_source);
        services.AddScoped<FakeCatalogProvider>();
        services.AddScoped<IEntitlementCatalogProvider>(sp => sp.GetRequiredService<FakeCatalogProvider>());
        if (catalogStore)
        {
            services.AddSingleton<IEntitlementCatalogStore>(new InMemoryEntitlementCatalogStore());
        }

        _provider = services.BuildServiceProvider();
        return new BillingService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _access,
            BillingTestKit.Settings(timeout),
            _provider.GetRequiredService<IServiceProviderIsService>(),
            new FakeUnitOfWork(),
            new FakeAuditLog(),
            new FakeAdminContext(),
            _time,
            _logger);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
