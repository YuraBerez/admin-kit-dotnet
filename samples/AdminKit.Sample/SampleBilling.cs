using AdminKit.StoreBilling;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.Sample;

/// <summary>
/// The StoreBilling side of the sample: a small code catalog and the in-memory entitlements store
/// (one instance only; use the EF Core store in production). AdminKit then shows the catalog as
/// editable, because the in-memory store is also an <c>IEntitlementCatalogStore</c>.
/// </summary>
internal static class SampleBilling
{
    public static IServiceCollection AddSampleStoreBilling(this IServiceCollection services)
    {
        services.AddStoreBilling().AddEntitlements(e => e
            .AddFeature("no_ads", "No ads")
            .AddFeature("offline_maps", "Offline maps")
            .AddEntitlement("premium", "no_ads", "offline_maps")
            .MapProduct(Store.AppStore, "com.example.premium.monthly", "premium")
            .MapProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "monthly" }, "premium")
            .UseInMemoryStore());
        return services;
    }
}

/// <summary>
/// A dead-letter store with synthetic rows. A real host reads its own notification inbox table
/// here and returns no payload, token or personal data.
/// </summary>
internal sealed class SampleDeadLetterStore : IAdminBillingDeadLetterStore
{
    private static readonly AdminBillingDeadLetter[] Rows =
    [
        new()
        {
            Id = "1",
            Store = Store.AppStore,
            Environment = StoreEnvironment.Sandbox,
            NotificationId = "00000000-0000-0000-0000-000000000001",
            Kind = NotificationKind.SubscriptionRenewed,
            ReceivedAt = new DateTimeOffset(2026, 1, 10, 8, 0, 0, TimeSpan.Zero),
            DeadLetteredAt = new DateTimeOffset(2026, 1, 10, 9, 30, 0, TimeSpan.Zero),
            Attempts = 5,
            LastError = "No stored grant for this purchase.",
        },
    ];

    public Task<AdminBillingDeadLetterList> ListAsync(AdminBillingDeadLetterQuery query, CancellationToken cancellationToken)
    {
        var rows = Rows.Where(r => query.Store is null || r.Store == query.Store).ToList();
        return Task.FromResult(new AdminBillingDeadLetterList
        {
            Items = [.. rows.Skip(query.PageIndex * query.PageSize).Take(query.PageSize)],
            TotalCount = rows.Count,
        });
    }
}
