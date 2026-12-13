using AdminKit.Modules;
using AdminKit.TestModule;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Users;

/// <summary>The numbers of the built-in user widgets on the real user service, the real widget cache and a fake store.</summary>
public sealed class AdminUserStatsReaderTests
{
    private static readonly TimeSpan Kyiv = TimeSpan.FromHours(2);

    private static AdminUserStatsReader Reader(UserTestKit kit, string? zone = null)
    {
        if (zone is not null)
        {
            kit.Services.GetRequiredService<IOptions<AdminKitOptions>>().Value.Dashboard.TimeZone = zone;
        }

        return kit.Circuit.ServiceProvider.GetRequiredService<AdminUserStatsReader>();
    }

    private static void Add(UserTestKit kit, params DateTimeOffset[] created)
    {
        foreach (var at in created)
        {
            kit.Data.Users.Add(new FakeUser("customer", Guid.NewGuid().ToString("N"), "User", CreatedAt: at));
        }
    }

    [Fact]
    public async Task New_users_compare_today_with_earlier_days_at_the_same_elapsed_time()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        Add(
            kit,
            At(2026, 12, 4, 2), At(2026, 12, 4, 11), At(2026, 12, 4, 13), // today: 2 so far, 1 later
            At(2026, 12, 3, 1), At(2026, 12, 3, 5), At(2026, 12, 3, 11), At(2026, 12, 3, 15), // yesterday: 3 until 12:00
            At(2026, 11, 27, 10), At(2026, 11, 27, 18), // the same weekday last week: 1 until 12:00
            At(2026, 11, 4, 3), At(2026, 11, 4, 6), At(2026, 11, 4, 12)); // the same day last month: 2 until 12:00 (12:00 is not before 12:00)

        var stats = await Reader(kit).NewAsync("users.customer.new", kit.Type("customer"));

        Assert.Equal(2, stats.Today);
        Assert.Equal(3, stats.Yesterday);
        Assert.Equal(1, stats.SameWeekdayLastWeek);
        Assert.Equal(2, stats.SameDayLastMonth);
    }

    [Fact]
    public async Task Periods_are_complete_days_against_the_equal_days_before_them_and_all_time_counts_everyone()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        Add(
            kit,
            At(2026, 12, 4, 1), // today: in no period
            At(2026, 11, 27, 0), At(2026, 12, 3, 23), // the last 7 days are 27 Nov to 3 Dec: both edges count
            At(2026, 11, 26, 23), At(2026, 11, 20, 0), // the 7 days before: 20 to 26 Nov
            At(2026, 11, 19, 23), // before both 7-day periods, inside the 30 days
            At(2026, 11, 4, 0), // the first day of the last 30 days
            At(2026, 11, 3, 23), At(2026, 10, 5, 0)); // the 30 days before: 5 Oct to 3 Nov
        var seeded = kit.Data.Users.Count(u => u.Type == "customer");

        var stats = await Reader(kit).NewAsync("users.customer.new", kit.Type("customer"));

        Assert.Equal(2, stats.Last7Days);
        Assert.Equal(2, stats.Previous7Days);
        Assert.Equal(6, stats.Last30Days);
        Assert.Equal(2, stats.Previous30Days);
        Assert.Equal(seeded, stats.AllTime);
        Assert.Equal(30, stats.PerDay.Count);
        Assert.Equal(new DateOnly(2026, 11, 5), stats.PerDay[0].Day);
        Assert.Equal(new DateOnly(2026, 12, 4), stats.PerDay[^1].Day);
        Assert.Equal(1, stats.PerDay[^1].Count);
    }

    [Fact]
    public async Task On_a_day_with_a_clock_change_the_same_elapsed_time_is_real_elapsed_time()
    {
        // 29 March 2026 in Kyiv has 23 hours (the clocks go from 03:00 to 04:00). At 10:00 local, 9 hours of the day have passed.
        await using var kit = new UserTestKit(now: new DateTimeOffset(2026, 3, 29, 10, 0, 0, TimeSpan.FromHours(3))).AllowRead("customer");
        Add(
            kit,
            new DateTimeOffset(2026, 3, 29, 1, 0, 0, Kyiv), // today
            new DateTimeOffset(2026, 3, 28, 8, 30, 0, Kyiv), // yesterday, before 09:00 local: counts
            new DateTimeOffset(2026, 3, 28, 9, 30, 0, Kyiv), // yesterday, after 9 hours: does not count
            new DateTimeOffset(2026, 3, 22, 8, 59, 0, Kyiv)); // a week before: counts

        var stats = await Reader(kit, "Europe/Kyiv").NewAsync("users.customer.new", kit.Type("customer"));

        Assert.Equal(1, stats.Today);
        Assert.Equal(1, stats.Yesterday);
        Assert.Equal(1, stats.SameWeekdayLastWeek);
        Assert.Equal(new DateOnly(2026, 3, 29), stats.PerDay[^1].Day);
        Assert.Equal(1, stats.PerDay[^1].Count);
    }

    [Fact]
    public async Task The_same_day_last_month_is_clamped_to_the_end_of_a_short_month()
    {
        await using var kit = new UserTestKit(now: new DateTimeOffset(2026, 3, 31, 12, 0, 0, TimeSpan.Zero)).AllowRead("customer");
        Add(kit, At(2026, 2, 28, 4), At(2026, 2, 28, 20), At(2026, 3, 3, 4));

        var stats = await Reader(kit).NewAsync("users.customer.new", kit.Type("customer"));

        Assert.Equal(1, stats.SameDayLastMonth);
    }

    [Fact]
    public void The_end_of_a_comparison_never_passes_the_end_of_its_day()
    {
        var start = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.FromHours(3));
        var next = new DateTimeOffset(2026, 10, 26, 0, 0, 0, TimeSpan.FromHours(2));

        // The day of the clock change back has 25 hours: 30 elapsed hours cannot pass its end.
        Assert.Equal(next, AdminUserStatsReader.SameElapsed(start, next, TimeSpan.FromHours(30)));
        Assert.Equal(start.AddHours(9), AdminUserStatsReader.SameElapsed(start, next, TimeSpan.FromHours(9)));
    }

    [Fact]
    public async Task Recently_active_users_count_the_last_sign_in_in_the_last_24_hours_7_and_30_days()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        foreach (var at in new DateTimeOffset?[] { At(2026, 12, 4, 11), At(2026, 12, 3, 12), At(2026, 12, 3, 11), At(2026, 11, 27, 12), At(2026, 11, 20, 0), At(2026, 11, 4, 12), At(2026, 11, 4, 11), null })
        {
            kit.Data.Users.Add(new FakeUser("customer", Guid.NewGuid().ToString("N"), "User") { LastSignInAt = at });
        }

        var stats = await Reader(kit).ActiveAsync("users.customer.active", kit.Type("customer"));

        Assert.Equal(2, stats.Day);
        Assert.Equal(4, stats.Week);
        Assert.Equal(6, stats.Month);
    }

    [Fact]
    public async Task Blocked_unconfirmed_and_latest_come_from_the_store()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        Add(kit, At(2026, 12, 4, 9));

        var reader = Reader(kit);
        var blocked = await reader.BlockedAsync("users.customer.blocked", kit.Type("customer"));
        var unconfirmed = await reader.UnconfirmedAsync("users.customer.unconfirmed", kit.Type("customer"));
        var latest = await reader.LatestAsync("users.customer.latest", kit.Type("customer"));

        Assert.Equal(1, blocked);
        Assert.Equal(1, unconfirmed);
        Assert.Equal(At(2026, 12, 4, 9), latest[0].CreatedAt);
        Assert.True(latest.Count <= AdminUserStatsReader.LatestCount);
    }

    [Fact]
    public async Task A_second_read_comes_from_the_cache_and_the_cache_does_not_hide_a_missing_permission()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        var reader = Reader(kit);

        await reader.BlockedAsync("users.customer.blocked", kit.Type("customer"));
        var calls = kit.Data.Calls.Count;
        await reader.BlockedAsync("users.customer.blocked", kit.Type("customer"));

        Assert.Equal(calls, kit.Data.Calls.Count);

        kit.Authorization.Allowed.Clear();
        var denied = await Assert.ThrowsAsync<AdminForbiddenException>(() => reader.BlockedAsync("users.customer.blocked", kit.Type("customer")));
        Assert.Equal("users.customer.read", denied.Permission);
        Assert.Equal(calls, kit.Data.Calls.Count);
    }

    [Fact]
    public async Task Two_widgets_and_two_user_types_never_share_a_cached_result()
    {
        await using var kit = new UserTestKit().AllowRead("customer").AllowRead("partner");
        var reader = Reader(kit);

        var customers = await reader.BlockedAsync("users.customer.blocked", kit.Type("customer"));
        var partners = await reader.BlockedAsync("users.partner.blocked", kit.Type("partner"));

        Assert.Equal(1, customers);
        Assert.Equal(0, partners);
    }

    [Fact]
    public async Task A_widget_is_available_only_when_the_store_supports_its_parts()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.StatsParts = AdminUserStatsParts.Blocked | AdminUserStatsParts.Created;
        var reader = Reader(kit);
        var customer = kit.Type("customer");

        Assert.True(await reader.IsAvailableAsync(new AdminUserStatsWidget(customer, AdminUserStatsKinds.Blocked, AdminUserStatsParts.Blocked)));
        Assert.True(await reader.IsAvailableAsync(new AdminUserStatsWidget(customer, AdminUserStatsKinds.New, AdminUserStatsParts.Created)));
        Assert.False(await reader.IsAvailableAsync(new AdminUserStatsWidget(customer, AdminUserStatsKinds.Active, AdminUserStatsParts.LastSignIn)));
        Assert.False(await reader.IsAvailableAsync(new AdminUserStatsWidget(customer, AdminUserStatsKinds.Unconfirmed, AdminUserStatsParts.EmailConfirmation)));
    }

    [Fact]
    public async Task A_store_that_fails_hides_its_widgets_instead_of_breaking_the_dashboard()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.Throw = new InvalidOperationException("secret detail");

        var available = await Reader(kit).IsAvailableAsync(new AdminUserStatsWidget(kit.Type("customer"), AdminUserStatsKinds.Blocked, AdminUserStatsParts.Blocked));

        Assert.False(available);
    }

    [Fact]
    public async Task Only_a_user_type_with_a_stats_store_gets_widgets()
    {
        await using var kit = new UserTestKit();

        var ids = kit.Services.GetRequiredService<AdminModuleCatalog>().Widgets.Where(w => w.Widget.UserStats is not null).Select(w => w.Id).Order(StringComparer.Ordinal).ToList();

        string[] kinds = ["active", "blocked", "latest", "new", "unconfirmed"];
        Assert.Equal([.. kinds.Select(k => $"users.customer.{k}"), .. kinds.Select(k => $"users.partner.{k}")], ids);
        Assert.All(kit.Services.GetRequiredService<AdminModuleCatalog>().Widgets.Where(w => w.Widget.UserStats is not null), w => Assert.Equal($"users.{w.Widget.UserStats!.Type.Key}.read", w.Widget.Permission));
    }

    private static DateTimeOffset At(int year, int month, int day, int hour) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);
}
