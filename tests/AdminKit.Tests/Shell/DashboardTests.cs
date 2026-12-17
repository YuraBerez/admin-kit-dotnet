using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Shell;

public sealed class DashboardTests : ShellTestContext
{
    private readonly Guid _admin = Guid.NewGuid();
    private readonly ListLogger<AdminSlot> _log = new();
    private readonly ListLogger<Dashboard> _dashboardLog = new();
    private readonly SlotInstances _instances = new();

    public DashboardTests()
    {
        AdminState.Set(Principals.Admin(_admin));
        Services.AddSingleton<ILogger<AdminSlot>>(_log);
        Services.AddSingleton<ILogger<Dashboard>>(_dashboardLog);
        Services.AddSingleton(_instances);
    }

    [Fact]
    public void Renders_the_title_the_empty_state_and_the_version()
    {
        var dashboard = Render<Dashboard>();

        Assert.Equal("Dashboard", dashboard.Find("h1").TextContent.Trim());
        Assert.Contains("No widgets yet.", dashboard.Markup, StringComparison.Ordinal);
        Assert.Equal($"AdminKit {AdminKitInfo.Version}", dashboard.Find(".adminkit-version").TextContent.Trim());
        Assert.False(string.IsNullOrWhiteSpace(AdminKitInfo.Version));
    }

    [Fact]
    public void A_widget_without_its_permission_is_not_rendered_and_the_others_render_in_order()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        UseWidgets(b => b
            .AddDashboardWidget<StockWidget>("Stock", EvaluatorKit.Read, order: 2)
            .AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read, order: 1)
            .AddDashboardWidget<SecretWidget>("Secret", EvaluatorKit.Secret, order: 0));

        var dashboard = Render<Dashboard>();

        // Widget IDs: module ID and registration position (Stock 0, Sales 1); no type name in the markup.
        Assert.Equal(["test.1", "test.0"], dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget")));
        Assert.DoesNotContain(typeof(SalesWidget).Namespace!, dashboard.Markup, StringComparison.Ordinal);
        Assert.Equal(["Sales", "Stock"], dashboard.FindAll(".adminkit-widget-title").Select(t => t.TextContent.Trim()));
        Assert.Equal(["SalesWidget", "StockWidget"], dashboard.FindAll("p.slot").Select(p => p.TextContent));
        Assert.DoesNotContain("Secret", dashboard.Markup, StringComparison.Ordinal);
        Assert.Equal(0, _instances[typeof(SecretWidget)]);
        Assert.Empty(dashboard.FindAll(".adminkit-empty"));
    }

    [Fact]
    public void A_widget_that_its_availability_hides_is_not_rendered_and_the_others_stay()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        Services.AddSingleton<IAdminWidgetAvailability>(new FixedAvailability("test.0", false));
        Services.AddSingleton<IAdminWidgetAvailability>(new FixedAvailability("test.1", true));
        UseWidgets(b => b
            .AddDashboardWidget<StockWidget>("Stock", EvaluatorKit.Read, order: 2)
            .AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read, order: 1));

        var dashboard = Render<Dashboard>();

        dashboard.WaitForAssertion(() => Assert.Equal(["test.1"], dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget"))));
        Assert.Equal(0, _instances[typeof(StockWidget)]);
    }

    [Fact]
    public void The_availability_is_not_asked_for_a_widget_the_admin_may_not_see()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        var secret = new FixedAvailability("test.1", true);
        Services.AddSingleton<IAdminWidgetAvailability>(secret);
        UseWidgets(b => b
            .AddDashboardWidget<StockWidget>("Stock", EvaluatorKit.Read, order: 1)
            .AddDashboardWidget<SecretWidget>("Secret", EvaluatorKit.Secret, order: 2));

        Render<Dashboard>();

        Assert.Empty(secret.Scopes);
    }

    [Fact]
    public void An_availability_that_throws_hides_its_widget_and_the_others_stay()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        Services.AddSingleton<IAdminWidgetAvailability>(new FixedAvailability("test.0", true) { Throws = true });
        UseWidgets(b => b
            .AddDashboardWidget<StockWidget>("Stock", EvaluatorKit.Read, order: 2)
            .AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read, order: 1));

        var dashboard = Render<Dashboard>();

        dashboard.WaitForAssertion(() => Assert.Equal(["test.1"], dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget"))));
    }

    [Fact]
    public void All_availability_checks_of_one_load_share_one_scope()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        var first = new FixedAvailability("test.0", true);
        var second = new FixedAvailability("test.1", true);
        Services.AddSingleton<IAdminWidgetAvailability>(first);
        Services.AddSingleton<IAdminWidgetAvailability>(second);
        UseWidgets(b => b
            .AddDashboardWidget<StockWidget>("Stock", EvaluatorKit.Read, order: 2)
            .AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read, order: 1));

        var dashboard = Render<Dashboard>();

        dashboard.WaitForAssertion(() => Assert.Equal(2, first.Scopes.Count + second.Scopes.Count));
        Assert.Single(first.Scopes.Concat(second.Scopes).Distinct());
    }

    [Fact]
    public void A_throwing_availability_is_logged_with_the_widget_id()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        Services.AddSingleton<IAdminWidgetAvailability>(new FixedAvailability("test.0", true) { Throws = true });
        UseWidgets(b => b.AddDashboardWidget<StockWidget>("Stock", EvaluatorKit.Read, order: 1));

        var dashboard = Render<Dashboard>();

        dashboard.WaitForAssertion(() => Assert.Single(_dashboardLog.Entries));
        var entry = _dashboardLog.Entries[0];
        Assert.Contains("test.0", entry.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(entry.Exception);
    }

    [Fact]
    public async Task A_check_that_ignores_its_token_cannot_block_past_the_limit_and_is_logged()
    {
        var log = new ListLogger<Dashboard>();
        var slow = new GatedAvailability("w");

        var available = await AdminWidgetAvailabilityRunner.RunAsync([slow], "w", NewScope(), TimeSpan.FromMilliseconds(50), log, CancellationToken.None);

        Assert.False(available);
        var entry = Assert.Single(log.Entries);
        Assert.Contains("took longer", entry.Message, StringComparison.Ordinal);
        Assert.Contains("w", entry.Message, StringComparison.Ordinal);
        slow.Gate.SetResult(true);
    }

    [Fact]
    public async Task The_next_check_after_an_abandoned_one_runs_in_a_new_scope_and_the_old_scope_lives_until_the_abandoned_check_ends()
    {
        var log = new ListLogger<Dashboard>();
        var slow = new GatedAvailability("a");
        var next = new FixedAvailability("b", true);
        await using var scope = NewScope();
        var first = scope.Services;

        Assert.False(await AdminWidgetAvailabilityRunner.RunAsync([slow], "a", scope, TimeSpan.FromMilliseconds(50), log, CancellationToken.None));
        Assert.True(await AdminWidgetAvailabilityRunner.RunAsync([next], "b", scope, TimeSpan.FromSeconds(5), log, CancellationToken.None));

        Assert.NotSame(first, Assert.Single(next.Scopes));
        Assert.NotNull(first.GetService<IServiceProvider>());
        slow.Gate.SetResult(true);
        await Task.Delay(100);
        Assert.Throws<ObjectDisposedException>(() => first.GetService<IServiceProvider>());
    }

    [Fact]
    public async Task A_timeout_thrown_by_the_check_itself_is_a_failure_with_the_exception()
    {
        var log = new ListLogger<Dashboard>();
        var check = new FixedAvailability("w", true) { Fault = new TimeoutException("store") };

        Assert.False(await AdminWidgetAvailabilityRunner.RunAsync([check], "w", NewScope(), TimeSpan.FromSeconds(5), log, CancellationToken.None));

        var entry = Assert.Single(log.Entries);
        Assert.DoesNotContain("took longer", entry.Message, StringComparison.Ordinal);
        Assert.IsType<TimeoutException>(entry.Exception);
    }

    [Fact]
    public async Task A_cancellation_thrown_by_the_check_itself_is_a_failure_with_the_exception()
    {
        var log = new ListLogger<Dashboard>();
        var check = new FixedAvailability("w", true) { Fault = new OperationCanceledException() };

        Assert.False(await AdminWidgetAvailabilityRunner.RunAsync([check], "w", NewScope(), TimeSpan.FromSeconds(5), log, CancellationToken.None));

        var entry = Assert.Single(log.Entries);
        Assert.DoesNotContain("took longer", entry.Message, StringComparison.Ordinal);
        Assert.IsType<OperationCanceledException>(entry.Exception);
    }

    private AdminWidgetAvailabilityRunner.Scope NewScope()
    {
        var provider = Services.BuildServiceProvider();
        return new AdminWidgetAvailabilityRunner.Scope(() => provider.CreateAsyncScope());
    }

    [Fact]
    public async Task A_check_that_honors_its_token_is_canceled_at_the_limit_and_is_logged()
    {
        var log = new ListLogger<Dashboard>();

        var available = await AdminWidgetAvailabilityRunner.RunAsync([new TokenAvailability("w")], "w", NewScope(), TimeSpan.FromMilliseconds(50), log, CancellationToken.None);

        Assert.False(available);
        Assert.Contains("took longer", Assert.Single(log.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_canceled_page_token_ends_the_check_without_a_log()
    {
        var log = new ListLogger<Dashboard>();
        using var page = new CancellationTokenSource();
        var run = AdminWidgetAvailabilityRunner.RunAsync([new TokenAvailability("w")], "w", NewScope(), TimeSpan.FromSeconds(30), log, page.Token);
        await page.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task A_page_that_closes_during_a_check_ends_without_a_log()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        var gate = new GatedAvailability("test.0");
        Services.AddSingleton<IAdminWidgetAvailability>(gate);
        UseWidgets(b => b.AddDashboardWidget<StockWidget>("Stock", EvaluatorKit.Read, order: 1));

        var dashboard = Render<Dashboard>();
        await dashboard.InvokeAsync(() => dashboard.Instance.Dispose());
        gate.Gate.SetResult(true);

        Assert.Empty(_dashboardLog.Entries);
    }

    private sealed class GatedAvailability(string id) : IAdminWidgetAvailability
    {
        public TaskCompletionSource<bool> Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string WidgetId => id;

        public ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken) => new(Gate.Task);
    }

    private sealed class TokenAvailability(string id) : IAdminWidgetAvailability
    {
        public string WidgetId => id;

        public async ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return true;
        }
    }

    private sealed class FixedAvailability(string id, bool available) : IAdminWidgetAvailability
    {
        public List<IServiceProvider> Scopes { get; } = [];

        public bool Throws { get; init; }

        public Exception? Fault { get; init; }

        public string WidgetId => id;

        public async ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            Scopes.Add(services);
            await Task.Yield();
            if (Fault is not null)
            {
                throw Fault;
            }

            return Throws ? throw new InvalidOperationException("broken") : available;
        }
    }

    [Fact]
    public void A_sensitive_widget_needs_an_MFA_session()
    {
        Grants.Custom(_admin, EvaluatorKit.Secret);
        UseWidgets(b => b.AddDashboardWidget<SecretWidget>("Secret", EvaluatorKit.Secret));

        Assert.Empty(Render<Dashboard>().FindAll("[data-adminkit-widget]"));

        AdminState.Set(Principals.Admin(_admin, mfa: true));
        Assert.Single(Render<Dashboard>().FindAll("[data-adminkit-widget]"));
    }

    [Fact]
    public void Without_a_visible_widget_the_dashboard_shows_the_empty_text()
    {
        UseWidgets(b => b.AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read));

        var dashboard = Render<Dashboard>();

        Assert.Contains("No widgets yet.", dashboard.Find(".adminkit-empty").TextContent, StringComparison.Ordinal);
        Assert.Empty(dashboard.FindAll("[data-adminkit-widget]"));
        Assert.Equal(0, _instances[typeof(SalesWidget)]);
    }

    [Fact]
    public void A_throwing_widget_shows_the_error_text_and_the_other_widgets_render()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        UseWidgets(b => b
            .AddDashboardWidget<ThrowingWidget>("Broken", EvaluatorKit.Read, order: 0)
            .AddDashboardWidget<AsyncThrowingWidget>("Broken later", EvaluatorKit.Read, order: 1)
            .AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read, order: 2));

        var dashboard = Render<Dashboard>();

        dashboard.WaitForAssertion(() => Assert.Equal(2, dashboard.FindAll(".adminkit-slot-error").Count));
        var widgets = dashboard.FindAll("[data-adminkit-widget]");
        Assert.Equal(3, widgets.Count);
        Assert.Contains("This part could not be shown.", widgets[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("This part could not be shown.", widgets[1].TextContent, StringComparison.Ordinal);
        Assert.Equal("SalesWidget", widgets[2].QuerySelector("p.slot")!.TextContent);
        Assert.DoesNotContain("widget failed", dashboard.Markup, StringComparison.Ordinal);

        // Logged with the module ID; the details go to the log only.
        Assert.Equal(2, _log.Entries.Count(e => e.Level == LogLevel.Error && e.Message.Contains("'test'", StringComparison.Ordinal)));
        Assert.Contains(_log.Entries, e => e.Message.Contains(typeof(ThrowingWidget).FullName!, StringComparison.Ordinal) && e.Exception!.Message == "widget failed");
    }

    [Fact]
    public void A_denied_widget_shows_the_access_text_of_its_reason_and_is_not_logged_as_an_error()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        UseWidgets(b => b
            .AddDashboardWidget<ForbiddenWidget>("Denied", EvaluatorKit.Read, order: 0)
            .AddDashboardWidget<MfaForbiddenWidget>("Needs MFA", EvaluatorKit.Read, order: 1)
            .AddDashboardWidget<ThrowingWidget>("Broken", EvaluatorKit.Read, order: 2)
            .AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read, order: 3));

        var dashboard = Render<Dashboard>();

        dashboard.WaitForAssertion(() => Assert.Equal(2, dashboard.FindAll(".adminkit-forbidden").Count));
        var widgets = dashboard.FindAll("[data-adminkit-widget]");

        // MissingPermission: the access text, no step-up link, no general error text.
        Assert.Equal("You do not have the permission for this action.", widgets[0].QuerySelector(".adminkit-forbidden")!.TextContent.Trim());
        Assert.Null(widgets[0].QuerySelector(".adminkit-forbidden-step-up"));
        Assert.Null(widgets[0].QuerySelector(".adminkit-slot-error"));

        // MfaRequired: the MFA text and a link to the step-up page that comes back here (no redirect).
        Assert.Equal("This action needs a session with two-factor sign-in.", widgets[1].QuerySelector(".adminkit-forbidden")!.TextContent.Trim());
        Assert.Equal("step-up?ReturnUrl=%2F", widgets[1].QuerySelector("a.adminkit-forbidden-step-up")!.GetAttribute("href"));
        Assert.Equal("http://localhost/", Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri);

        // A real crash stays a crash; the other widget renders.
        Assert.Contains("This part could not be shown.", widgets[2].QuerySelector(".adminkit-slot-error")!.TextContent, StringComparison.Ordinal);
        Assert.Equal("SalesWidget", widgets[3].QuerySelector("p.slot")!.TextContent);

        // Denials: debug lines only (the check logs the denial); the crash: one error 111.
        var errors = _log.Entries.Where(e => e.Level == LogLevel.Error).ToList();
        Assert.Contains(typeof(ThrowingWidget).FullName!, Assert.Single(errors).Message, StringComparison.Ordinal);
        Assert.Equal(2, _log.Entries.Count(e => e.Level == LogLevel.Debug && e.Message.Contains("was denied the permission", StringComparison.Ordinal)));
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Debug && e.Message.Contains("'test.secret': MfaRequired", StringComparison.Ordinal));
    }

    [Fact]
    public void A_widget_whose_event_handler_throws_is_contained()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        UseWidgets(b => b
            .AddDashboardWidget<ClickThrowingWidget>("Clicks", EvaluatorKit.Read, order: 0)
            .AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read, order: 1));
        var dashboard = Render<Dashboard>();

        dashboard.Find("button.throw").Click();

        dashboard.WaitForAssertion(() => Assert.Single(dashboard.FindAll(".adminkit-slot-error")));
        Assert.Empty(dashboard.FindAll("button.throw"));
        Assert.Equal("SalesWidget", dashboard.Find("p.slot").TextContent);
    }

    [Fact]
    public void A_widget_goes_after_a_role_change_that_removes_its_permission()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        UseWidgets(b => b.AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read));
        var dashboard = Render<Dashboard>();
        Assert.Single(dashboard.FindAll("[data-adminkit-widget]"));

        Grants.Clear(_admin);
        PublishRoleChange();

        dashboard.WaitForAssertion(() => Assert.Empty(dashboard.FindAll("[data-adminkit-widget]")));
        Assert.NotNull(dashboard.Find(".adminkit-empty"));
    }

    [Fact]
    public void A_widget_with_a_key_has_the_key_in_its_ID_and_the_host_can_disable_or_reorder_it()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        UseWidgets(
            b => b
                .AddKeyedDashboardWidget<StockWidget>("stock", "Stock", EvaluatorKit.Read, order: 0)
                .AddKeyedDashboardWidget<SalesWidget>("sales", "Sales", EvaluatorKit.Read, order: 1)
                .AddKeyedDashboardWidget<SecretWidget>("secret", "Secret", EvaluatorKit.Read, order: 2),
            o => o.Dashboard
                .Widget("test.stock", w => w.Order = 5)
                .Widget("test.secret", w => w.Enabled = false));

        var dashboard = Render<Dashboard>();

        Assert.Equal(["test.sales", "test.stock"], dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget")));
        Assert.Equal(0, _instances[typeof(SecretWidget)]);
    }

    [Fact]
    public void The_width_is_one_two_or_three_columns_and_the_host_can_change_it()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        UseWidgets(
            b => b
                .AddKeyedDashboardWidget<StockWidget>("stock", "Stock", EvaluatorKit.Read, order: 0, width: AdminWidgetWidth.Third)
                .AddKeyedDashboardWidget<SalesWidget>("sales", "Sales", EvaluatorKit.Read, order: 1)
                .AddKeyedDashboardWidget<SecretWidget>("secret", "Secret", EvaluatorKit.Read, order: 2, width: AdminWidgetWidth.TwoThirds),
            o => o.Dashboard.Widget("test.secret", w => w.Width = AdminWidgetWidth.Full));

        var items = Render<Dashboard>().FindAll(".adminkit-widgets > .mud-grid-item");

        Assert.Equal(3, items.Count);
        Assert.Contains("mud-grid-item-md-4", items[0].ClassName, StringComparison.Ordinal);
        Assert.Contains("mud-grid-item-md-8", items[1].ClassName, StringComparison.Ordinal);
        Assert.Contains("mud-grid-item-md-12", items[2].ClassName, StringComparison.Ordinal);
    }

    [Fact]
    public void The_host_parameters_reach_the_component_and_the_context_is_cascaded()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        UseWidgets(
            b => b.AddKeyedDashboardWidget<ParameterWidget>("greet", "Greeting", EvaluatorKit.Read),
            o =>
            {
                o.Dashboard.TimeZone = "Etc/GMT-2";
                o.Dashboard.Widget("test.greet", w => w.Parameters["greeting"] = "Hello");
            });

        var dashboard = Render<Dashboard>();

        Assert.Equal("Hello|test.greet|Etc/GMT-2|greeting", dashboard.Find("p.param").TextContent);
    }

    private void UseWidgets(Action<IAdminModuleBuilder> configure, Action<AdminKitOptions> options)
    {
        UseWidgets(configure);
        var value = new AdminKitOptions { TotpIssuer = "Example Admin" };
        options(value);
        Services.AddSingleton(Options.Create(value));
    }

    private void UseWidgets(Action<IAdminModuleBuilder> configure) => Services.AddSingleton(SlotKit.Catalog(configure));
}
