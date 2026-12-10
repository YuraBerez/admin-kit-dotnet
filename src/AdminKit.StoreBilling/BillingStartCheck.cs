using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling;

/// <summary>
/// The start checks of the billing module that need the built container (B5, B6;
/// docs/plans/subscriptions.md, section 4). They run with the AdminKit start checks, so every
/// error goes into one <see cref="OptionsValidationException"/>.
/// </summary>
internal sealed partial class BillingStartCheck(IServiceProviderIsService services, ILogger<BillingStartCheck> logger) : IValidateOptions<AdminKitOptions>
{
    public ValidateOptionsResult Validate(string? name, AdminKitOptions options)
    {
        // B5.
        var missing = new[] { typeof(IEntitlementService), typeof(IEntitlementStore) }
            .Where(t => !services.IsService(t))
            .Select(t => t.Name)
            .ToList();
        if (missing.Count > 0)
        {
            return ValidateOptionsResult.Fail(
                $"AddStoreBilling: {string.Join(" and ", missing)} {(missing.Count == 1 ? "is" : "are")} not registered. " +
                "Call services.AddStoreBilling().AddEntitlements(e => ...) with an entitlements store, for example UseInMemoryStore(), UseEntityFrameworkCoreStore<TContext>() (StoreBilling 0.3.x) or UsePostgreSqlStore<TContext>() (StoreBilling 1.x, or the SQL Server or SQLite equivalent).");
        }

        // B6.
        if (!services.IsService(typeof(IEntitlementCatalogStore)))
        {
            LogReadOnlyCatalog(logger);
        }

        return ValidateOptionsResult.Success;
    }

    [LoggerMessage(EventId = 1200, Level = LogLevel.Information, Message = "No IEntitlementCatalogStore is registered: the billing catalog is read-only in the admin.")]
    private static partial void LogReadOnlyCatalog(ILogger logger);
}
