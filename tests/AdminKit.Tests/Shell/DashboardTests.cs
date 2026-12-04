using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit.Tests.Shell;

public sealed class DashboardTests : ShellTestContext
{
    private readonly Guid _admin = Guid.NewGuid();
    private readonly ListLogger<AdminSlot> _log = new();
    private readonly SlotInstances _instances = new();

    public DashboardTests()
    {
        AdminState.Set(Principals.Admin(_admin));
        Services.AddSingleton<ILogger<AdminSlot>>(_log);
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

        Assert.Equal([typeof(SalesWidget).FullName, typeof(StockWidget).FullName], dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget")));
        Assert.Equal(["Sales", "Stock"], dashboard.FindAll(".adminkit-widget-title").Select(t => t.TextContent.Trim()));
        Assert.Equal(["SalesWidget", "StockWidget"], dashboard.FindAll("p.slot").Select(p => p.TextContent));
        Assert.DoesNotContain("Secret", dashboard.Markup, StringComparison.Ordinal);
        Assert.Equal(0, _instances[typeof(SecretWidget)]);
        Assert.Empty(dashboard.FindAll(".adminkit-empty"));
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

    private void UseWidgets(Action<IAdminModuleBuilder> configure) => Services.AddSingleton(SlotKit.Catalog(configure));
}
