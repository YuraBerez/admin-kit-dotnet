using AdminKit.Modules;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Users;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Users;

/// <summary>A stats store whose counts a test sets; a range count is the number of its dates that are in the range.</summary>
internal sealed class ScriptedStatsStore : IAdminUserStatsStore
{
    public AdminUserStatsParts Supported { get; set; } = AdminUserStatsParts.Created | AdminUserStatsParts.LastSignIn | AdminUserStatsParts.Blocked | AdminUserStatsParts.EmailConfirmation;

    public List<DateTimeOffset> Created { get; } = [];

    public List<DateTimeOffset> SignIns { get; } = [];

    public long Blocked { get; set; }

    public long Unconfirmed { get; set; }

    public List<AdminUserSummary> Latest { get; } = [];

    /// <summary>When true the store ignores the requested count, like a broken store.</summary>
    public bool IgnoreCount { get; set; }

    public Exception? Throw { get; set; }

    public Task<long> CountCreatedAsync(DateTimeOffset since, DateTimeOffset before, CancellationToken cancellationToken) =>
        Run(() => Created.LongCount(d => d >= since && d < before));

    public Task<IReadOnlyList<AdminDayCount>> CountCreatedPerDayAsync(DateOnly firstDay, int days, TimeZoneInfo zone, CancellationToken cancellationToken) =>
        Run<IReadOnlyList<AdminDayCount>>(() => [.. Enumerable.Range(0, days).Select(i => firstDay.AddDays(i)).Select(day => new AdminDayCount(day, Created.LongCount(d => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(d, zone).DateTime) == day)))]);

    public Task<long> CountActiveAsync(DateTimeOffset since, DateTimeOffset before, CancellationToken cancellationToken) =>
        Run(() => SignIns.LongCount(d => d >= since && d < before));

    public Task<long> CountBlockedAsync(CancellationToken cancellationToken) => Run(() => Blocked);

    public Task<long> CountUnconfirmedEmailAsync(CancellationToken cancellationToken) => Run(() => Unconfirmed);

    public Task<IReadOnlyList<AdminUserSummary>> LatestCreatedAsync(int count, CancellationToken cancellationToken) =>
        Run<IReadOnlyList<AdminUserSummary>>(() => [.. Latest.Take(IgnoreCount ? int.MaxValue : count)]);

    public Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    private Task<T> Run<T>(Func<T> read) => Throw is { } failure ? Task.FromException<T>(failure) : Task.FromResult(read());
}

public sealed class UserStatsWidgetTests : UserShellContext
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private readonly Guid _admin = Guid.NewGuid();
    private readonly ScriptedStatsStore _store = new();

    public UserStatsWidgetTests()
    {
        AdminState.Set(Principals.Admin(_admin));
        Grants.Custom(_admin, "users.customer.read");
        UserService.Stats["customer"] = _store;
        Services.AddSingleton<IMemoryCache>(new MemoryCache(new MemoryCacheOptions()));
        Services.AddSingleton<AdminWidgetCache>();
        Services.AddScoped<AdminUserStatsReader>();
    }

    private IRenderedComponent<UserStatsWidget> Widget(string kind)
    {
        var cut = Render<UserStatsWidget>(p => p.Add(x => x.UserType, "customer").Add(x => x.Kind, kind));
        cut.WaitForState(() => cut.FindAll(".adminkit-state-loading").Count == 0);
        return cut;
    }

    private static string[] Texts(IRenderedComponent<UserStatsWidget> cut, string selector) => [.. cut.FindAll(selector).Select(e => e.TextContent.Trim())];

    [Fact]
    public void New_users_show_the_tiles_the_comparisons_and_the_30_day_chart()
    {
        _store.Created.AddRange([Now.AddHours(-3), Now.AddHours(-30), Now.AddHours(-31), Now.AddHours(-32), Now.AddDays(-7).AddHours(-4), Now.AddDays(-35)]);

        var cut = Widget(AdminUserStatsKinds.New);

        Assert.Equal(["Today", "Last 7 days", "Last 30 days", "All time"], Texts(cut, ".adminkit-stat-label"));
        Assert.Equal(["1", "4", "4", "6"], Texts(cut, ".adminkit-stat-value"));
        Assert.Contains("vs yesterday, same time", cut.Markup, StringComparison.Ordinal);
        var rows = cut.FindAll(".adminkit-user-compare li");
        Assert.Equal(2, rows.Count);
        Assert.Contains("Same weekday last week", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Same day last month", rows[1].TextContent, StringComparison.Ordinal);
        Assert.Single(cut.FindAll(".adminkit-trend-svg"));
        Assert.Contains("New users per day", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_against_a_previous_value_of_zero_shows_a_dash_not_infinity()
    {
        _store.Created.Add(Now.AddHours(-3));

        var cut = Widget(AdminUserStatsKinds.New);

        var today = cut.FindAll(".adminkit-stat-tile")[0];
        Assert.Contains("—", today.QuerySelector(".adminkit-stat-delta")!.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("∞", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Infinity", cut.Markup, StringComparison.Ordinal);
        Assert.All(cut.FindAll(".adminkit-user-compare li"), li =>
        {
            Assert.Equal("—", li.QuerySelector("[aria-hidden=true]")!.TextContent);
            Assert.Equal("No value to compare with", li.QuerySelector(".adminkit-sr-only")!.TextContent);
        });
    }

    [Fact]
    public void A_rise_and_a_fall_show_the_percent_in_the_comparison_rows()
    {
        // Today 2 so far; the same weekday last week 4 (a fall of 50%) and the same day last month 1 (a rise of 100%).
        _store.Created.AddRange([Now.AddHours(-3), Now.AddHours(-2), Now.AddDays(-7).AddHours(-1), Now.AddDays(-7).AddHours(-2), Now.AddDays(-7).AddHours(-3), Now.AddDays(-7).AddHours(-5), new DateTimeOffset(2026, 11, 4, 8, 0, 0, TimeSpan.Zero)]);

        var cut = Widget(AdminUserStatsKinds.New);

        var rows = cut.FindAll(".adminkit-user-compare li");
        Assert.Equal(["▼", "50%"], rows[0].QuerySelectorAll("[aria-hidden=true]").Select(e => e.TextContent));
        Assert.Equal(["▲", "100%"], rows[1].QuerySelectorAll("[aria-hidden=true]").Select(e => e.TextContent));
        Assert.Equal("Down 50%", rows[0].QuerySelector(".adminkit-sr-only")!.TextContent);
        Assert.Equal("Up 100%", rows[1].QuerySelector(".adminkit-sr-only")!.TextContent);
    }

    [Fact]
    public void Recently_active_shows_the_three_windows_the_stickiness_and_the_snapshot_note()
    {
        _store.SignIns.AddRange([Now.AddHours(-1), Now.AddHours(-30), Now.AddDays(-10), Now.AddDays(-20)]);

        var cut = Widget(AdminUserStatsKinds.Active);

        Assert.Equal(["Last 24 hours", "Last 7 days", "Last 30 days", "Stickiness (24 hours / 30 days)"], Texts(cut, ".adminkit-stat-label"));
        Assert.Equal(["1", "2", "4", "25%"], Texts(cut, ".adminkit-stat-value"));
        Assert.Contains("A snapshot from the last sign-in of each user. It has no history.", cut.Find(".adminkit-user-note").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Stickiness_is_a_dash_when_nobody_was_active_in_30_days()
    {
        var cut = Widget(AdminUserStatsKinds.Active);

        Assert.Equal(["0", "0", "0", "—"], Texts(cut, ".adminkit-stat-value"));
    }

    [Fact]
    public void Blocked_and_unconfirmed_show_one_tile_each()
    {
        _store.Blocked = 3;
        _store.Unconfirmed = 12;

        var blocked = Widget(AdminUserStatsKinds.Blocked);
        var unconfirmed = Widget(AdminUserStatsKinds.Unconfirmed);

        Assert.Equal(["Blocked", "3"], [.. Texts(blocked, ".adminkit-stat-label"), .. Texts(blocked, ".adminkit-stat-value")]);
        Assert.Equal(["Unconfirmed e-mail", "12"], [.. Texts(unconfirmed, ".adminkit-stat-label"), .. Texts(unconfirmed, ".adminkit-stat-value")]);
    }

    [Fact]
    public void Latest_registrations_link_to_the_user_card_and_the_id_is_encoded()
    {
        _store.Latest.Add(new AdminUserSummary { Id = "c/2+x", DisplayName = "Bob Customer", Email = "bob@example.com", CreatedAt = new DateTimeOffset(2026, 12, 4, 9, 30, 0, TimeSpan.Zero) });
        _store.Latest.Add(new AdminUserSummary { Id = "c-1", DisplayName = "Ada Customer" });

        var cut = Widget(AdminUserStatsKinds.Latest);

        var links = cut.FindAll(".adminkit-user-latest a");
        Assert.Equal(["users/customer/details?id=c%2F2%2Bx", "users/customer/details?id=c-1"], links.Select(a => a.GetAttribute("href")));
        Assert.Equal(["Bob Customer", "Ada Customer"], links.Select(a => a.TextContent));
        Assert.Contains("bob@example.com", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Latest_registrations_skip_bad_rows_and_never_show_more_than_the_requested_count()
    {
        _store.IgnoreCount = true;
        _store.Latest.Add(new AdminUserSummary { Id = string.Empty, DisplayName = "No id" });
        _store.Latest.Add(new AdminUserSummary { Id = "n-1", DisplayName = null! });
        _store.Latest.Add(new AdminUserSummary { Id = "u-1", DisplayName = "User 1" });
        _store.Latest.Add(new AdminUserSummary { Id = "u-1", DisplayName = "Repeated" });
        for (var i = 2; i <= 9; i++)
        {
            _store.Latest.Add(new AdminUserSummary { Id = $"u-{i}", DisplayName = $"User {i}" });
        }

        var cut = Widget(AdminUserStatsKinds.Latest);

        Assert.Equal(["User 1", "User 2", "User 3", "User 4", "User 5"], cut.FindAll(".adminkit-user-latest a").Select(a => a.TextContent));
    }

    [Fact]
    public void Latest_registrations_without_a_user_show_the_empty_text()
    {
        var cut = Widget(AdminUserStatsKinds.Latest);

        Assert.Contains("No users yet.", cut.Find(".adminkit-state-empty").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failing_store_shows_a_fixed_error_text_and_a_retry_that_loads_again()
    {
        _store.Throw = new InvalidOperationException("secret detail");
        _store.Blocked = 2;

        var cut = Widget(AdminUserStatsKinds.Blocked);

        Assert.Contains("The user numbers could not be loaded.", cut.Find(".adminkit-state-error").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("secret detail", cut.Markup, StringComparison.Ordinal);

        _store.Throw = null;
        cut.Find(".adminkit-state-error button").Click();
        cut.WaitForAssertion(() => Assert.Equal(["2"], Texts(cut, ".adminkit-stat-value")));
    }

    [Fact]
    public void A_user_widget_without_the_read_permission_is_not_rendered()
    {
        Grants.Clear(_admin);
        _store.Blocked = 7;
        var dashboard = Dashboard();

        Assert.Empty(dashboard.FindAll("[data-adminkit-widget]"));
        Assert.Empty(dashboard.FindAll(".adminkit-stat-value"));
    }

    [Fact]
    public void The_dashboard_lists_the_widgets_with_the_type_name_and_hides_a_widget_whose_part_is_missing()
    {
        _store.Supported = AdminUserStatsParts.Blocked | AdminUserStatsParts.Created;

        var dashboard = Dashboard();

        // The order is the order of the kinds. The partner store has no stats capability: it has no widget at all.
        Assert.Equal(
            ["users.customer.new", "users.customer.blocked", "users.customer.latest"],
            dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget")));
        Assert.Equal(["New users: Customers", "Blocked users: Customers", "Latest registrations: Customers"], dashboard.FindAll(".adminkit-widget-title").Select(t => t.TextContent.Trim()));
    }

    [Fact]
    public void A_host_can_turn_a_user_widget_off_by_its_id()
    {
        var options = new AdminKitOptions { TotpIssuer = "Example Admin" };
        options.Dashboard.Widget("users.customer.latest", w => w.Enabled = false);
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(options));

        var dashboard = Dashboard();

        Assert.DoesNotContain(dashboard.FindAll("[data-adminkit-widget]"), w => w.GetAttribute("data-adminkit-widget") == "users.customer.latest");
        Assert.Contains(dashboard.FindAll("[data-adminkit-widget]"), w => w.GetAttribute("data-adminkit-widget") == "users.customer.new");
    }

    private IRenderedComponent<Dashboard> Dashboard()
    {
        UseUserActions();
        var dashboard = Render<Dashboard>();
        dashboard.WaitForState(() => dashboard.FindAll(".adminkit-state-loading").Count == 0);
        return dashboard;
    }
}
