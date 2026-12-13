using AdminKit.Modules;
using Microsoft.Extensions.Logging;

namespace AdminKit.Users;

/// <summary>The counts of the "new users" widget. "Same time" ranges end at the same elapsed time of their day.</summary>
internal sealed record AdminNewUsersStats(
    long Today,
    long Yesterday,
    long SameWeekdayLastWeek,
    long SameDayLastMonth,
    long Last7Days,
    long Previous7Days,
    long Last30Days,
    long Previous30Days,
    long AllTime,
    IReadOnlyList<AdminDayCount> PerDay);

/// <summary>The counts of the "recently active" widget: users whose last sign-in is in the last 24 hours, 7 and 30 days.</summary>
internal sealed record AdminActiveUsersStats(long Day, long Week, long Month);

/// <summary>
/// Reads the numbers of the built-in user widgets from the stats store of a user type. Each read checks
/// the read permission first (the cache key has no admin), then goes through the widget cache and
/// <see cref="IAdminUserService"/>. All day boundaries come from the dashboard time zone.
/// </summary>
internal sealed partial class AdminUserStatsReader(
    IAdminUserService users,
    AdminWidgetCache cache,
    AdminDashboardTimeZone zone,
    IAdminAuthorization authorization,
    TimeProvider time,
    ILogger<AdminUserStatsReader> logger)
{
    public const int LatestCount = 5;
    public const int SparklineDays = 30;

    /// <summary>True when the store supports every part of the widget. A failing store hides the widget (the failure is logged).</summary>
    public async Task<bool> IsAvailableAsync(AdminUserStatsWidget widget, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(widget);
        try
        {
            var supported = await users.ReadStatsAsync(widget.Type, "supported", (store, _) => Task.FromResult(store.Supported), cancellationToken).ConfigureAwait(false);
            return (supported & widget.Needs) == widget.Needs;
        }
        catch (AdminUserStoreException ex)
        {
            LogUnavailable(logger, widget.Type.Key, ex);
            return false;
        }
    }

    public async Task<AdminNewUsersStats> NewAsync(string widgetId, AdminUserType type, CancellationToken cancellationToken = default)
    {
        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await cache.GetOrAddAsync(widgetId, $"{type.Key}:new", ct => users.ReadStatsAsync(type, "stats_new", LoadNewAsync, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminActiveUsersStats> ActiveAsync(string widgetId, AdminUserType type, CancellationToken cancellationToken = default)
    {
        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await cache.GetOrAddAsync(widgetId, $"{type.Key}:active", ct => users.ReadStatsAsync(type, "stats_active", LoadActiveAsync, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> BlockedAsync(string widgetId, AdminUserType type, CancellationToken cancellationToken = default)
    {
        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await cache.GetOrAddAsync(widgetId, $"{type.Key}:blocked", ct => users.ReadStatsAsync(type, "stats_blocked", (s, c) => s.CountBlockedAsync(c), ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> UnconfirmedAsync(string widgetId, AdminUserType type, CancellationToken cancellationToken = default)
    {
        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await cache.GetOrAddAsync(widgetId, $"{type.Key}:unconfirmed", ct => users.ReadStatsAsync(type, "stats_unconfirmed", (s, c) => s.CountUnconfirmedEmailAsync(c), ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AdminUserSummary>> LatestAsync(string widgetId, AdminUserType type, CancellationToken cancellationToken = default)
    {
        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await cache.GetOrAddAsync(widgetId, $"{type.Key}:latest", ct => users.ReadStatsAsync(type, "stats_latest", LoadLatestAsync, ct), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The end of a comparison range that has the same elapsed time since the start of its day as now has since the start of today.
    /// It never passes the end of that day (a day with a clock change can be 23 or 25 hours long).
    /// </summary>
    internal static DateTimeOffset SameElapsed(DateTimeOffset dayStart, DateTimeOffset nextDayStart, TimeSpan elapsed)
    {
        var end = dayStart + elapsed;
        return end > nextDayStart ? nextDayStart : end;
    }

    private async Task<AdminNewUsersStats> LoadNewAsync(IAdminUserStatsStore store, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var today = zone.Today;
        var start = zone.StartOfDay(today);
        var elapsed = now > start ? now - start : TimeSpan.Zero;

        async Task<long> SameTimeAsync(DateOnly day)
        {
            var from = zone.StartOfDay(day);
            return await store.CountCreatedAsync(from, SameElapsed(from, zone.StartOfDay(day.AddDays(1)), elapsed), ct).ConfigureAwait(false);
        }

        Task<long> Days(int from, int to) => store.CountCreatedAsync(zone.StartOfDay(today.AddDays(from)), zone.StartOfDay(today.AddDays(to)), ct);

        // One store call after the other: a store over one DbContext cannot run two queries at once.
        var current = await store.CountCreatedAsync(start, now, ct).ConfigureAwait(false);
        var yesterday = await SameTimeAsync(today.AddDays(-1)).ConfigureAwait(false);
        var week = await SameTimeAsync(today.AddDays(-7)).ConfigureAwait(false);
        var month = await SameTimeAsync(today.AddMonths(-1)).ConfigureAwait(false);
        var last7 = await Days(-7, 0).ConfigureAwait(false);
        var previous7 = await Days(-14, -7).ConfigureAwait(false);
        var last30 = await Days(-30, 0).ConfigureAwait(false);
        var previous30 = await Days(-60, -30).ConfigureAwait(false);
        var all = await store.CountCreatedAsync(DateTimeOffset.MinValue, now, ct).ConfigureAwait(false);
        var perDay = await store.CountCreatedPerDayAsync(today.AddDays(1 - SparklineDays), SparklineDays, zone.Zone, ct).ConfigureAwait(false);
        return new AdminNewUsersStats(current, yesterday, week, month, last7, previous7, last30, previous30, all, perDay);
    }

    // The same checks as a user search: a row without a valid ID or display name, or with a repeated ID, is skipped; rows past the count are dropped.
    private async Task<IReadOnlyList<AdminUserSummary>> LoadLatestAsync(IAdminUserStatsStore store, CancellationToken ct)
    {
        var rows = await store.LatestCreatedAsync(LatestCount, ct).ConfigureAwait(false);
        const string operation = "stats_latest";
        if (rows is null)
        {
            LogBadData(logger, operation);
            return [];
        }

        var items = new List<AdminUserSummary>(Math.Min(rows.Count, LatestCount));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in rows)
        {
            if (item is null || item.Id is not { Length: > 0 and <= AdminUserService.MaxUserIdLength } || string.IsNullOrWhiteSpace(item.DisplayName) || ids.Contains(item.Id))
            {
                LogBadData(logger, operation);
                continue;
            }

            if (items.Count == LatestCount)
            {
                LogTooManyRows(logger, rows.Count, LatestCount);
                break;
            }

            ids.Add(item.Id);
            items.Add(item);
        }

        return items;
    }

    private async Task<AdminActiveUsersStats> LoadActiveAsync(IAdminUserStatsStore store, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var day = await store.CountActiveAsync(now.AddDays(-1), now, ct).ConfigureAwait(false);
        var week = await store.CountActiveAsync(now.AddDays(-7), now, ct).ConfigureAwait(false);
        var month = await store.CountActiveAsync(now.AddDays(-30), now, ct).ConfigureAwait(false);
        return new AdminActiveUsersStats(day, week, month);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stats store returned a user without a valid ID or display name, a repeated ID, or no list, in {Operation}. It is skipped.")]
    private static partial void LogBadData(ILogger logger, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stats store returned {Count} latest users for a request of {Requested}. The extra users are dropped.")]
    private static partial void LogTooManyRows(ILogger logger, int count, int requested);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stats store of user type '{UserType}' failed; its dashboard widgets are hidden.")]
    private static partial void LogUnavailable(ILogger logger, string userType, Exception exception);
}
