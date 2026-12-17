using AdminKit.StoreBilling.Widgets;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using MudBlazor.Services;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>A statistics query for the tests: it records each call and answers from a table.</summary>
internal sealed class FakeStatistics : ISubscriptionStatisticsQueries
{
    public List<PeriodStatisticsQuery> Periods { get; } = [];

    public List<StoreEnvironments> ActiveCalls { get; } = [];

    public ActiveSubscriptions Active { get; set; } = new(new Dictionary<Store, int> { [Store.GooglePlay] = 3, [Store.AppStore] = 5 }, 7);

    /// <summary>The answer of a period; by default zeros. Set it to throw.</summary>
    public Func<PeriodStatisticsQuery, SubscriptionPeriodStatistics> Period { get; set; } = _ => Stats();

    public static SubscriptionPeriodStatistics Stats(int started = 0, int autoRenewOff = 0, int expired = 0, int activeAtStart = 0, int churned = 0, int cohort = 0, int converted = 0) =>
        new(started, 0, 0, autoRenewOff, 0, expired, 0, activeAtStart, churned, cohort, converted);

    public Task<ActiveSubscriptions> GetActiveSubscriptionsAsync(StoreEnvironments environments, DateTimeOffset now, CancellationToken ct = default)
    {
        ActiveCalls.Add(environments);
        return Task.FromResult(Active);
    }

    public Task<SubscriptionPeriodStatistics> GetPeriodStatisticsAsync(PeriodStatisticsQuery query, CancellationToken ct = default)
    {
        Periods.Add(query);
        return Task.FromResult(Period(query));
    }

    public Task<IReadOnlyList<DailyStatistics>> GetDailyStatisticsAsync(DailyStatisticsQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException("The widgets use the period query.");
}

/// <summary>The subscription widgets (docs/dashboard.md): the numbers, the periods, the cache, the permission and the error text.</summary>
public sealed class WidgetTests : BunitContext
{
    // Saturday 2026-12-05 12:00 UTC; the dashboard zone is UTC.
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeStatistics _stats = new();
    private readonly FakeAuthorization _access = new("billing.read");
    private readonly FakeDeadLetterSource _letters = new();

    public WidgetTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        Services.AddSingleton<IMemoryCache>(new MemoryCache(new MemoryCacheOptions()));
        Services.AddSingleton(Options.Create(new AdminKitOptions()));
        Services.AddSingleton<AdminWidgetCache>();
        Services.AddScoped<AdminDashboardTimeZone>();
        Services.AddScoped<ISubscriptionStatisticsQueries>(_ => _stats);
        Services.AddSingleton<IAdminAuthorization>(_access);
        Services.AddSingleton(new AdminStoreBillingOptions { OperationTimeout = TimeSpan.FromSeconds(5) }.UseDeadLetters<FakeDeadLetterStore>().Build());
        Services.AddSingleton(_letters);
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        Services.AddSingleton<IAdminUnitOfWork>(new FakeUnitOfWork());
        Services.AddSingleton<IAdminAuditLog>(new FakeAuditLog());
        Services.AddSingleton<IAdminContext>(new FakeAdminContext());
        Services.AddScoped<BillingService>();
    }

    private IRenderedComponent<T> RenderWidget<T>(string id)
        where T : Microsoft.AspNetCore.Components.IComponent =>
        Render<T>(p => p.AddCascadingValue(new AdminWidgetContext(id, TimeZoneInfo.Utc, new Dictionary<string, object?>())));

    private static DateTimeOffset At(int month, int day, int hour = 0) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_active_widget_shows_the_subscribers_the_stores_and_a_trend_of_14_days()
    {
        _stats.Period = q => FakeStatistics.Stats(activeAtStart: q.From.Day);

        var widget = RenderWidget<ActiveSubscriptionsWidget>("billing.active");

        widget.WaitForAssertion(() => Assert.Contains("7", widget.Find(".adminkit-stat-value").TextContent, StringComparison.Ordinal));
        Assert.Equal(["App Store 5", "Google Play 3"], widget.FindAll(".adminkit-billing-stores li").Select(li => string.Join(' ', li.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
        Assert.Equal(14, _stats.Periods.Count);
        Assert.Equal(At(11, 22), _stats.Periods[0].From);
        Assert.Equal(At(12, 5), _stats.Periods[13].From);
        Assert.All(_stats.Periods, p => Assert.Equal(StoreEnvironments.Production, p.Environments));
        Assert.Equal([StoreEnvironments.Production], _stats.ActiveCalls);
        Assert.NotEmpty(widget.FindAll(".adminkit-trend-line"));
        Assert.Contains("StoreBilling 1.1.0", widget.Find(".adminkit-billing-note").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_active_tile_compares_with_the_active_subscribers_7_days_ago()
    {
        _stats.Active = new(new Dictionary<Store, int> { [Store.AppStore] = 5 }, 10);
        _stats.Period = q => FakeStatistics.Stats(activeAtStart: q.From.Day == 28 ? 5 : 1);

        var widget = RenderWidget<ActiveSubscriptionsWidget>("billing.active");

        widget.WaitForAssertion(() => Assert.Contains("100%", widget.Find(".adminkit-stat-delta").TextContent, StringComparison.Ordinal));
        Assert.Contains("▲", widget.Find(".adminkit-stat-delta").TextContent, StringComparison.Ordinal);
        Assert.Contains("7 days ago", widget.Find(".adminkit-stat-delta").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sandbox_checkbox_adds_the_sandbox_environment_and_the_default_is_production_only()
    {
        var widget = RenderWidget<ActiveSubscriptionsWidget>("billing.active");
        widget.WaitForAssertion(() => Assert.NotEmpty(widget.FindAll(".adminkit-stat-tile")));
        Assert.False(widget.Find(".adminkit-billing-sandbox input").HasAttribute("checked"));

        widget.Find(".adminkit-billing-sandbox input").Change(true);

        widget.WaitForAssertion(() => Assert.Equal(2, _stats.ActiveCalls.Count));
        Assert.Equal(StoreEnvironments.Production | StoreEnvironments.Sandbox, _stats.ActiveCalls[1]);
        Assert.Contains(_stats.Periods, p => p.Environments == (StoreEnvironments.Production | StoreEnvironments.Sandbox));
    }

    [Fact]
    public void The_activity_widget_compares_today_with_the_same_elapsed_time_and_the_periods_with_the_ones_before()
    {
        _stats.Period = q => (q.From, q.To) switch
        {
            _ when q.From == At(12, 5) => FakeStatistics.Stats(started: 6, autoRenewOff: 2, expired: 1, activeAtStart: 100, churned: 4),
            _ when q.From == At(12, 4) => FakeStatistics.Stats(started: 3, autoRenewOff: 2, expired: 2, activeAtStart: 100, churned: 2),
            _ when q.From == At(11, 28) && q.To == At(12, 5) => FakeStatistics.Stats(started: 20, activeAtStart: 200, churned: 10),
            _ when q.From == At(11, 21) => FakeStatistics.Stats(started: 10, activeAtStart: 200, churned: 20),
            _ => FakeStatistics.Stats(),
        };

        var widget = RenderWidget<SubscriptionActivityWidget>("billing.activity");

        widget.WaitForAssertion(() => Assert.Equal(4, widget.FindAll("[data-adminkit-billing-metric]").Count));
        var created = widget.Find("[data-adminkit-billing-metric=new]");
        var tiles = created.QuerySelectorAll(".adminkit-stat-tile");
        Assert.Equal("6", tiles[0].QuerySelector(".adminkit-stat-value")!.TextContent);
        Assert.Contains("▲", tiles[0].QuerySelector(".adminkit-stat-delta")!.TextContent, StringComparison.Ordinal);
        Assert.Contains("100%", tiles[0].QuerySelector(".adminkit-stat-delta")!.TextContent, StringComparison.Ordinal);
        Assert.Equal("20", tiles[1].QuerySelector(".adminkit-stat-value")!.TextContent);
        Assert.Contains("vs previous period", tiles[1].TextContent, StringComparison.Ordinal);

        // Churn is a rate: 4 of 100 today, 10 of 200 in 7 days.
        var churn = widget.Find("[data-adminkit-billing-metric=churn]").QuerySelectorAll(".adminkit-stat-value");
        Assert.Equal("4%", churn[0].TextContent);
        Assert.Equal("5%", churn[1].TextContent);

        // The same elapsed time (12 hours) of yesterday, the same weekday and the same day of the month before.
        Assert.Contains(_stats.Periods, p => p.From == At(12, 5) && p.To == At(12, 5, 12));
        Assert.Contains(_stats.Periods, p => p.From == At(12, 4) && p.To == At(12, 4, 12));
        Assert.Contains(_stats.Periods, p => p.From == At(11, 28) && p.To == At(11, 28, 12));
        Assert.Contains(_stats.Periods, p => p.From == At(11, 5) && p.To == At(11, 5, 12));
        // Whole days: the last 7 and 30 days, and the days before them.
        Assert.Contains(_stats.Periods, p => p.From == At(11, 28) && p.To == At(12, 5));
        Assert.Contains(_stats.Periods, p => p.From == At(11, 21) && p.To == At(11, 28));
        Assert.Contains(_stats.Periods, p => p.From == At(11, 5) && p.To == At(12, 5));
        Assert.Contains(_stats.Periods, p => p.From == At(10, 6) && p.To == At(11, 5));
        Assert.All(_stats.Periods, p => Assert.Equal(Now, p.Now));
        Assert.Equal(8, _stats.Periods.Count);
    }

    [Fact]
    public void A_churn_rate_without_subscribers_at_the_start_is_a_dash()
    {
        var widget = RenderWidget<SubscriptionActivityWidget>("billing.activity");

        widget.WaitForAssertion(() => Assert.Equal(4, widget.FindAll("[data-adminkit-billing-metric]").Count));
        Assert.Equal("—", widget.Find("[data-adminkit-billing-metric=churn] .adminkit-stat-value").TextContent);
    }

    [Fact]
    public void The_trial_widget_shows_the_conversion_of_mature_trials_against_the_period_before()
    {
        _stats.Period = q => q.From == At(11, 5)
            ? FakeStatistics.Stats(cohort: 20, converted: 5)
            : FakeStatistics.Stats(cohort: 10, converted: 1);

        var widget = RenderWidget<TrialConversionWidget>("billing.trials");

        widget.WaitForAssertion(() => Assert.Equal("25%", widget.Find(".adminkit-stat-value").TextContent));
        Assert.Contains("▲", widget.Find(".adminkit-stat-delta").TextContent, StringComparison.Ordinal);
        Assert.Equal(["20", "5"], widget.FindAll(".adminkit-stat-compare strong").Select(s => s.TextContent));
        Assert.Contains(_stats.Periods, p => p.From == At(11, 5) && p.To == At(12, 5));
        Assert.Contains(_stats.Periods, p => p.From == At(10, 6) && p.To == At(11, 5));
    }

    [Fact]
    public void The_dead_letter_widget_shows_the_count_and_a_link_to_the_page()
    {
        _letters.Result = (_, _) => Task.FromResult(new AdminBillingDeadLetterList { Items = [FakeDeadLetterSource.Letter(1)], TotalCount = 42 });

        var widget = RenderWidget<DeadLettersWidget>("billing.dead-letters");

        widget.WaitForAssertion(() => Assert.Equal("42", widget.Find(".adminkit-stat-value").TextContent));
        Assert.Equal("billing/dead-letters", widget.Find(".adminkit-billing-link a").GetAttribute("href"));
        Assert.Equal(1, _letters.Queries[0].PageSize);
        Assert.Null(_letters.Queries[0].Store);
    }

    [Fact]
    public void A_store_that_does_not_count_gives_a_lower_bound_with_a_plus_sign()
    {
        _letters.Result = (_, _) => Task.FromResult(new AdminBillingDeadLetterList { Items = [FakeDeadLetterSource.Letter(1)], HasMore = true });

        var widget = RenderWidget<DeadLettersWidget>("billing.dead-letters");

        // One item on the page and more after it: at least 2.
        widget.WaitForAssertion(() => Assert.Equal("2+", widget.Find(".adminkit-stat-value").TextContent));
    }

    [Fact]
    public void A_failed_read_shows_the_fixed_error_text_and_never_the_exception_text()
    {
        _stats.Period = _ => throw new InvalidOperationException("secret connection string");

        var widget = RenderWidget<SubscriptionActivityWidget>("billing.activity");

        widget.WaitForAssertion(() => Assert.NotEmpty(widget.FindAll(".adminkit-state-error")));
        Assert.Contains("The subscription statistics could not be loaded.", widget.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("secret connection string", widget.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void The_result_is_cached_for_one_widget_and_one_environment()
    {
        var first = RenderWidget<SubscriptionActivityWidget>("billing.activity");
        first.WaitForAssertion(() => Assert.NotEmpty(first.FindAll(".adminkit-stat-tile")));
        var reads = _stats.Periods.Count;

        var second = RenderWidget<SubscriptionActivityWidget>("billing.activity");
        second.WaitForAssertion(() => Assert.NotEmpty(second.FindAll(".adminkit-stat-tile")));

        Assert.Equal(reads, _stats.Periods.Count);
    }

    [Fact]
    public async Task Without_billing_read_the_service_throws_before_it_reads_the_store()
    {
        _access.Granted.Clear();
        using var scope = Services.CreateScope();
        var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
        var zone = scope.ServiceProvider.GetRequiredService<AdminDashboardTimeZone>();

        await Assert.ThrowsAsync<AdminForbiddenException>(() => billing.GetActiveStatsAsync(zone, false, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => billing.GetMovementStatsAsync(zone, false, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => billing.GetTrialStatsAsync(zone, false, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => billing.GetDeadLetterCountAsync(CancellationToken.None));
        Assert.Empty(_stats.Periods);
        Assert.Empty(_stats.ActiveCalls);
        Assert.Empty(_letters.Queries);
    }

    [Fact]
    public void The_statistics_are_available_only_when_the_store_gives_the_queries()
    {
        using var with = Services.BuildServiceProvider();
        var without = new ServiceCollection().AddScoped<ISubscriptionStatisticsQueries>(_ => null!).BuildServiceProvider();
        var missing = new ServiceCollection().BuildServiceProvider();

        Assert.True(BillingService.StatisticsAvailable(with));
        Assert.False(BillingService.StatisticsAvailable(without));
        Assert.False(BillingService.StatisticsAvailable(missing));
    }

    [Fact]
    public async Task The_module_registers_the_widgets_with_the_read_permission_and_hides_the_statistics_ones_without_the_queries()
    {
        var builder = new RecordingModuleBuilder("billing");
        new BillingModule(new AdminStoreBillingOptions().UseDeadLetters<FakeDeadLetterStore>().Build()).Configure(builder);

        Assert.Equal(["active", "activity", "trials", "dead-letters"], builder.Widgets.Select(w => w.Key));
        Assert.All(builder.Widgets, w => Assert.Equal("billing.read", w.Permission));
        var hidden = builder.Services.Where(d => d.ServiceType == typeof(IAdminWidgetAvailability)).Select(d => (IAdminWidgetAvailability)d.ImplementationInstance!).ToList();
        Assert.Equal(["billing.active", "billing.activity", "billing.trials"], hidden.Select(h => h.WidgetId));
        foreach (var h in hidden)
        {
            Assert.False(await h.IsAvailableAsync(new ServiceCollection().BuildServiceProvider(), CancellationToken.None));
        }
    }

    [Fact]
    public void Without_a_dead_letter_store_the_module_has_no_dead_letter_widget()
    {
        var builder = new RecordingModuleBuilder("billing");
        new BillingModule(new AdminStoreBillingOptions().Build()).Configure(builder);

        Assert.Equal(["active", "activity", "trials"], builder.Widgets.Select(w => w.Key));
    }
}
