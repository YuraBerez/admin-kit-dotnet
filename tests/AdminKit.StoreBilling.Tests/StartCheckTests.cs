using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
