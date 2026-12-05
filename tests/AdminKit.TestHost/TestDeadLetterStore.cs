using AdminKit.StoreBilling;
using StoreBilling;

namespace AdminKit.TestHost;

/// <summary>A dead-letter store with two synthetic rows, one per store; it filters by store.</summary>
public sealed class TestDeadLetterStore : IAdminBillingDeadLetterStore
{
    private static readonly AdminBillingDeadLetter[] Rows =
    [
        new()
        {
            Id = "dl-apple",
            Store = Store.AppStore,
            Environment = StoreEnvironment.Sandbox,
            NotificationId = "n-apple-1",
            Kind = NotificationKind.SubscriptionRenewed,
            ReceivedAt = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
            DeadLetteredAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
            Attempts = 5,
            LastError = "No grant for the original transaction.",
        },
        new()
        {
            Id = "dl-google",
            Store = Store.GooglePlay,
            ReceivedAt = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero),
            Attempts = 3,
        },
    ];

    /// <inheritdoc />
    public Task<AdminBillingDeadLetterList> ListAsync(AdminBillingDeadLetterQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rows = Rows.Where(r => query.Store is null || r.Store == query.Store).ToList();
        return Task.FromResult(new AdminBillingDeadLetterList
        {
            Items = [.. rows.Skip(query.PageIndex * query.PageSize).Take(query.PageSize)],
            TotalCount = rows.Count,
        });
    }
}
