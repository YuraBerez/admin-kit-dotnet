using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>The checks at host start (B5, B6).</summary>
public sealed class StartCheckTests
{
    [Fact]
    public void B5_without_the_entitlement_service_and_store_the_start_fails_with_the_fix()
    {
        var (check, _) = Check();

        var result = check.Validate(null, new AdminKitOptions());

        Assert.True(result.Failed);
        var message = Assert.Single(result.Failures!);
        Assert.Contains("AddStoreBilling: IEntitlementService and IEntitlementStore are not registered", message, StringComparison.Ordinal);
        Assert.Contains("services.AddStoreBilling().AddEntitlements(", message, StringComparison.Ordinal);
    }

    [Fact]
    public void B5_a_missing_entitlement_store_alone_fails()
    {
        var (check, _) = Check(typeof(IEntitlementService));

        var result = check.Validate(null, new AdminKitOptions());

        Assert.Contains("IEntitlementStore is not registered", Assert.Single(result.Failures!), StringComparison.Ordinal);
    }

    [Fact]
    public void B6_without_a_catalog_store_the_start_passes_and_logs_a_read_only_catalog()
    {
        var (check, logger) = Check(typeof(IEntitlementService), typeof(IEntitlementStore));

        var result = check.Validate(null, new AdminKitOptions());

        Assert.True(result.Succeeded);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("read-only in the admin", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void With_a_catalog_store_the_start_passes_without_a_log()
    {
        var (check, logger) = Check(typeof(IEntitlementService), typeof(IEntitlementStore), typeof(IEntitlementCatalogStore));

        Assert.True(check.Validate(null, new AdminKitOptions()).Succeeded);
        Assert.Empty(logger.Entries);
    }

    private static (BillingStartCheck Check, ListLogger<BillingStartCheck> Logger) Check(params Type[] registered)
    {
        var logger = new ListLogger<BillingStartCheck>();
        return (new BillingStartCheck(new Registered(registered), logger), logger);
    }

    private sealed class Registered(Type[] types) : IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => types.Contains(serviceType);
    }
}

/// <summary>The start check of the StoreBilling tables (B7).</summary>
public sealed class SchemaCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task B7_readable_tables_pass_and_the_probe_reads_one_empty_page_of_a_mapped_subject_type()
    {
        var store = Store.Create(fail: false);
        var stats = new FakeStatistics();
        var check = Check(store, stats);

        await check.StartedAsync(default);

        Assert.Equal(["ListManualGrantsAsync", "ListStoreGrantsAsync"], Store.Of(store).Calls.Select(c => c.Method));
        Assert.All(Store.Of(store).Calls, c => Assert.Equal(new EntitlementSubject("partner_account", BillingSchemaCheck.ProbeSubjectId), c.Subject));
        var period = Assert.Single(stats.Periods);
        Assert.Equal((Now.AddMinutes(-1), Now, Now), (period.From, period.To, period.Now));
    }

    [Fact]
    public async Task B7_a_store_that_cannot_read_its_tables_logs_the_fix_and_does_not_stop_the_start()
    {
        var logger = new ListLogger<BillingSchemaCheck>();
        var check = Check(Store.Create(fail: true), null, logger);

        await check.StartedAsync(default);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.StartsWith("AddStoreBilling: the StoreBilling tables cannot be read (InvalidOperationException: relation \"manual_grants\" does not exist).", entry.Message, StringComparison.Ordinal);
        Assert.Contains("migration", entry.Message, StringComparison.Ordinal);
        Assert.Contains("BackgroundService.ExecuteAsync", entry.Message, StringComparison.Ordinal);
        Assert.Equal("relation \"manual_grants\" does not exist", entry.Exception!.Message);
    }

    [Fact]
    public async Task B7_missing_event_tables_of_the_statistics_queries_are_logged()
    {
        var logger = new ListLogger<BillingSchemaCheck>();
        var stats = new FakeStatistics { Period = _ => throw new InvalidOperationException("relation \"subscription_events\" does not exist") };
        var check = Check(Store.Create(fail: false), stats, logger);

        await check.StartedAsync(default);

        Assert.Contains("subscription_events", Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task B7_a_cancelled_start_still_throws_the_cancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var store = Store.Create(fail: false);
        Store.Of(store).Cancel = true;

        await Assert.ThrowsAsync<OperationCanceledException>(() => Check(store, null).StartedAsync(cts.Token));
    }

    [Fact]
    public async Task B7_without_a_store_the_check_leaves_the_error_to_B5()
    {
        await Check(null, null).StartedAsync(default);
    }

    [Fact]
    public async Task B7_the_other_lifecycle_steps_do_nothing()
    {
        var store = Store.Create(fail: true);
        var check = Check(store, null);

        await check.StartingAsync(default);
        await check.StartAsync(default);
        await check.StoppingAsync(default);
        await check.StopAsync(default);
        await check.StoppedAsync(default);

        Assert.Empty(Store.Of(store).Calls);
    }

    private static BillingSchemaCheck Check(IEntitlementStore? store, FakeStatistics? stats, ListLogger<BillingSchemaCheck>? logger = null)
    {
        var services = new ServiceCollection();
        if (store is not null)
        {
            services.AddSingleton(store);
        }

        if (stats is not null)
        {
            services.AddScoped<ISubscriptionStatisticsQueries>(_ => stats);
        }

        var settings = new AdminStoreBillingOptions().MapUserType("partner", "partner_account").Build();
        return new BillingSchemaCheck(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), settings, new FakeTimeProvider(Now), logger ?? new ListLogger<BillingSchemaCheck>());
    }

    /// <summary>A store that records its reads, or fails each read as a missing table does.</summary>
    public class Store : System.Reflection.DispatchProxy
    {
        public List<(string Method, EntitlementSubject? Subject)> Calls { get; } = [];

        public bool Fail { get; set; }

        public bool Cancel { get; set; }

        public static IEntitlementStore Create(bool fail)
        {
            var store = Create<IEntitlementStore, Store>();
            Of(store).Fail = fail;
            return store;
        }

        public static Store Of(IEntitlementStore store) => (Store)(object)store;

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            Calls.Add((targetMethod.Name, args?.OfType<EntitlementSubject>().FirstOrDefault()));
            if (Cancel)
            {
                return Task.FromException<IReadOnlyList<ManualGrant>>(new OperationCanceledException());
            }

            if (Fail)
            {
                return Task.FromException<IReadOnlyList<ManualGrant>>(new InvalidOperationException("relation \"manual_grants\" does not exist"));
            }

            return targetMethod.Name switch
            {
                "ListManualGrantsAsync" => Task.FromResult<IReadOnlyList<ManualGrant>>([]),
                "ListStoreGrantsAsync" => Task.FromResult<IReadOnlyList<StoreGrant>>([]),
                _ => throw new NotSupportedException(targetMethod.Name),
            };
        }
    }
}
