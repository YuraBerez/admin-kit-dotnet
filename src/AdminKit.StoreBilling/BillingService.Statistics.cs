using AdminKit.Components;
using Microsoft.Extensions.DependencyInjection;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling;

/// <summary>The active subscriptions now, and the subscriptions that were active at the start of each of the last days.</summary>
/// <param name="Subjects">Distinct subjects that have access now.</param>
/// <param name="ByStore">Distinct subjects for each store; a store without one is not in the map.</param>
/// <param name="Trend">The active chains at the start of each local day, oldest first.</param>
internal sealed record BillingActiveStats(int Subjects, IReadOnlyDictionary<Store, int> ByStore, IReadOnlyList<AdminTrendPoint> Trend);

/// <summary>The counts of today so far and of whole periods, with the periods to compare them with.</summary>
internal sealed record BillingMovementStats(
    SubscriptionPeriodStatistics Today,
    SubscriptionPeriodStatistics Yesterday,
    SubscriptionPeriodStatistics SameWeekday,
    SubscriptionPeriodStatistics SameDayLastMonth,
    SubscriptionPeriodStatistics Last7,
    SubscriptionPeriodStatistics Previous7,
    SubscriptionPeriodStatistics Last30,
    SubscriptionPeriodStatistics Previous30);

/// <summary>The trial counts of the last 30 days and of the 30 days before them.</summary>
internal sealed record BillingTrialStats(SubscriptionPeriodStatistics Last30, SubscriptionPeriodStatistics Previous30);

/// <summary>The dead-letter count. <see cref="Exact"/> is false when the host store does not count: the real count is at least <see cref="Count"/>.</summary>
internal sealed record BillingDeadLetterCount(long Count, bool Exact);

/// <summary>The subscription statistics for the dashboard widgets (StoreBilling.Entitlements 1.1.0, <see cref="ISubscriptionStatisticsQueries"/>).</summary>
internal sealed partial class BillingService
{
    /// <summary>The number of days of the active-subscriptions trend.</summary>
    public const int TrendDays = 14;

    /// <summary>The permission check of a widget. A widget calls it before it reads its cache.</summary>
    public Task EnsureReadAsync(CancellationToken cancellationToken) => access.EnsurePermissionAsync(BillingPermissions.Read, cancellationToken);

    /// <summary>True when the host's store gives the statistics queries. It creates a scope and builds the store, and reads no data.</summary>
    public static bool StatisticsAvailable(IServiceProvider provider)
    {
        try
        {
            using var scope = provider.GetRequiredService<IServiceScopeFactory>().CreateScope();
            return scope.ServiceProvider.GetService<ISubscriptionStatisticsQueries>() is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Active subscriptions now by store, and the trend of the last days (<c>billing.read</c>).</summary>
    public async Task<BillingActiveStats> GetActiveStatsAsync(AdminDashboardTimeZone zone, bool sandbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(zone);
        await EnsureReadAsync(cancellationToken).ConfigureAwait(false);
        var environments = Environments(sandbox);
        var now = time.GetUtcNow();
        var today = zone.Today;
        return await CallAsync(
            "statistics.active",
            async (provider, ct) =>
            {
                var queries = Queries(provider);
                var active = await queries.GetActiveSubscriptionsAsync(environments, now, ct).ConfigureAwait(false);
                var points = new List<AdminTrendPoint>(TrendDays);
                for (var i = TrendDays - 1; i >= 0; i--)
                {
                    var day = today.AddDays(-i);
                    var start = zone.StartOfDay(day);
                    if (start >= now)
                    {
                        continue;
                    }

                    var period = await queries.GetPeriodStatisticsAsync(Query(start, zone.StartOfDay(day.AddDays(1)), now, environments), ct).ConfigureAwait(false);
                    points.Add(new AdminTrendPoint(day, period.ActiveAtStart));
                }

                return new BillingActiveStats(active.Subjects, active.ByStore, points);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The counts of today so far against the same elapsed time of yesterday, of the same weekday last week and of
    /// the same day last month, and of the last 7 and 30 complete days against the days before them (<c>billing.read</c>).
    /// </summary>
    public async Task<BillingMovementStats> GetMovementStatsAsync(AdminDashboardTimeZone zone, bool sandbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(zone);
        await EnsureReadAsync(cancellationToken).ConfigureAwait(false);
        var environments = Environments(sandbox);
        var now = time.GetUtcNow();
        var today = zone.Today;
        var startOfToday = zone.StartOfDay(today);
        var elapsed = now - startOfToday;

        // The same elapsed time of an earlier day, never past the end of that day.
        (DateTimeOffset From, DateTimeOffset To) Same(DateOnly day)
        {
            var from = zone.StartOfDay(day);
            var end = from + elapsed;
            var cap = zone.StartOfDay(day.AddDays(1));
            return (from, end < cap ? end : cap);
        }

        (DateTimeOffset From, DateTimeOffset To) Days(int days, int back) =>
            (zone.StartOfDay(today.AddDays(-days * back)), zone.StartOfDay(today.AddDays(-days * (back - 1))));

        return await CallAsync(
            "statistics.movement",
            async (provider, ct) =>
            {
                var queries = Queries(provider);
                async Task<SubscriptionPeriodStatistics> ReadAsync((DateTimeOffset From, DateTimeOffset To) range) =>
                    await queries.GetPeriodStatisticsAsync(Query(range.From, range.To, now, environments), ct).ConfigureAwait(false);

                // One scope, one store: the reads run one after the other (a DbContext is not thread safe).
                return new BillingMovementStats(
                    await ReadAsync((startOfToday, now)).ConfigureAwait(false),
                    await ReadAsync(Same(today.AddDays(-1))).ConfigureAwait(false),
                    await ReadAsync(Same(today.AddDays(-7))).ConfigureAwait(false),
                    await ReadAsync(Same(today.AddMonths(-1))).ConfigureAwait(false),
                    await ReadAsync(Days(7, 1)).ConfigureAwait(false),
                    await ReadAsync(Days(7, 2)).ConfigureAwait(false),
                    await ReadAsync(Days(30, 1)).ConfigureAwait(false),
                    await ReadAsync(Days(30, 2)).ConfigureAwait(false));
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The trial counts of the last 30 complete days and of the 30 days before them (<c>billing.read</c>). The store counts only mature trials.</summary>
    public async Task<BillingTrialStats> GetTrialStatsAsync(AdminDashboardTimeZone zone, bool sandbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(zone);
        await EnsureReadAsync(cancellationToken).ConfigureAwait(false);
        var environments = Environments(sandbox);
        var now = time.GetUtcNow();
        var today = zone.Today;
        return await CallAsync(
            "statistics.trials",
            async (provider, ct) =>
            {
                var queries = Queries(provider);
                var last = await queries.GetPeriodStatisticsAsync(Query(zone.StartOfDay(today.AddDays(-30)), zone.StartOfDay(today), now, environments), ct).ConfigureAwait(false);
                var previous = await queries.GetPeriodStatisticsAsync(Query(zone.StartOfDay(today.AddDays(-60)), zone.StartOfDay(today.AddDays(-30)), now, environments), ct).ConfigureAwait(false);
                return new BillingTrialStats(last, previous);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The count of dead letters of all stores (<c>billing.read</c>), or null when the host set no dead-letter store.</summary>
    public async Task<BillingDeadLetterCount?> GetDeadLetterCountAsync(CancellationToken cancellationToken)
    {
        var page = await ListDeadLettersAsync(null, 0, 1, cancellationToken).ConfigureAwait(false);
        if (page is null)
        {
            return null;
        }

        return page.TotalCount is { } total
            ? new BillingDeadLetterCount(total, true)
            : new BillingDeadLetterCount(page.Items.Count + (page.HasMore ? 1 : 0), !page.HasMore);
    }

    private static StoreEnvironments Environments(bool sandbox) => sandbox ? StoreEnvironments.Production | StoreEnvironments.Sandbox : StoreEnvironments.Production;

    private static PeriodStatisticsQuery Query(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, StoreEnvironments environments) =>
        new() { From = from, To = to, Now = now, Environments = environments };

    private static ISubscriptionStatisticsQueries Queries(IServiceProvider provider) =>
        provider.GetService<ISubscriptionStatisticsQueries>()
        ?? throw new InvalidOperationException("The registered entitlement store does not implement ISubscriptionStatisticsQueries.");
}
