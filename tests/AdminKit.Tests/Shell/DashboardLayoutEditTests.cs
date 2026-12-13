using AdminKit.Data;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace AdminKit.Tests.Shell;

/// <summary>The own dashboard layout of an admin: the edit mode, the buttons and the merge with the stored rows (ADR-0017).</summary>
public sealed class DashboardLayoutEditTests : ShellTestContext
{
    private readonly Guid _admin = Guid.NewGuid();

    public DashboardLayoutEditTests()
    {
        AdminState.Set(Principals.Admin(_admin));
        Services.AddSingleton<ILogger<AdminSlot>>(new ListLogger<AdminSlot>());
        Services.AddSingleton(new SlotInstances());
        Grants.Custom(_admin, EvaluatorKit.Read);
        Services.AddSingleton(SlotKit.Catalog(b => b
            .AddDashboardWidget<StockWidget>("Stock", EvaluatorKit.Read, order: 0)
            .AddDashboardWidget<SalesWidget>("Sales", EvaluatorKit.Read, order: 1)
            .AddDashboardWidget<SecretWidget>("Secret", EvaluatorKit.Secret, order: 2)));
    }

    private static string[] Ids(AngleSharp.Dom.IElement root, string attribute) =>
        [.. root.QuerySelectorAll($"[{attribute}]").Select(e => e.GetAttribute(attribute)!)];

    [Fact]
    public void Stored_rows_hide_and_order_the_widgets()
    {
        Preferences.Rows.Add(new AdminDashboardPreference { WidgetId = "test.0", Hidden = true });
        Preferences.Rows.Add(new AdminDashboardPreference { WidgetId = "test.1", Position = 0 });

        var dashboard = Render<Dashboard>();

        Assert.Equal(["test.1"], dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget")));
    }

    [Fact]
    public void Customize_lists_only_the_widgets_the_admin_may_see_and_cancel_changes_nothing()
    {
        var dashboard = Render<Dashboard>();

        dashboard.Find(".adminkit-customize").Click();

        Assert.Equal(["test.0", "test.1"], dashboard.FindAll("[data-adminkit-layout-item]").Select(i => i.GetAttribute("data-adminkit-layout-item")));
        Assert.Empty(dashboard.FindAll("[data-adminkit-widget]"));
        dashboard.Find(".adminkit-layout-cancel").Click();
        Assert.Equal(2, dashboard.FindAll("[data-adminkit-widget]").Count);
        Assert.Equal(0, Preferences.Saves);
    }

    [Fact]
    public void Move_and_hide_then_save_stores_the_order_and_shows_it()
    {
        var dashboard = Render<Dashboard>();
        dashboard.Find(".adminkit-customize").Click();

        dashboard.FindAll(".adminkit-layout-down")[0].Click();
        Assert.Equal("Moved to position 2 of 2", dashboard.Find("[role=status]").TextContent);
        Assert.Equal(["test.1", "test.0"], dashboard.FindAll("[data-adminkit-layout-item]").Select(i => i.GetAttribute("data-adminkit-layout-item")));
        dashboard.FindAll(".adminkit-layout-toggle")[1].Click();
        Assert.Contains("Hidden", dashboard.Find(".adminkit-layout-hidden").TextContent, StringComparison.Ordinal);
        dashboard.Find(".adminkit-layout-save").Click();

        dashboard.WaitForAssertion(() => Assert.Equal(["test.1"], dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget"))));
        Assert.Equal([("test.1", false), ("test.0", true)], Preferences.Rows.OrderBy(r => r.Position).Select(r => (r.WidgetId, r.Hidden)));
    }

    [Fact]
    public void The_buttons_have_a_label_with_the_widget_title_and_the_ends_cannot_move_out()
    {
        var dashboard = Render<Dashboard>();
        dashboard.Find(".adminkit-customize").Click();

        Assert.Equal("Move Stock up", dashboard.FindAll(".adminkit-layout-up")[0].GetAttribute("aria-label"));
        Assert.True(dashboard.FindAll(".adminkit-layout-up")[0].HasAttribute("disabled"));
        Assert.True(dashboard.FindAll(".adminkit-layout-down")[1].HasAttribute("disabled"));
        Assert.Equal("Hide Sales", dashboard.FindAll(".adminkit-layout-toggle")[1].GetAttribute("aria-label"));
    }

    [Fact]
    public void Reset_asks_first_and_then_deletes_the_rows()
    {
        Preferences.Rows.Add(new AdminDashboardPreference { WidgetId = "test.0", Hidden = true });
        var provider = Render<MudDialogProvider>();
        var dashboard = Render<Dashboard>();
        dashboard.Find(".adminkit-customize").Click();

        dashboard.Find(".adminkit-layout-reset").Click();
        provider.WaitForAssertion(() => Assert.Contains("Delete your layout", provider.Markup, StringComparison.Ordinal));
        Assert.NotEmpty(Preferences.Rows);
        provider.WaitForAssertion(() => provider.Find(".adminkit-button-danger").Click());

        dashboard.WaitForAssertion(() => Assert.Equal(2, dashboard.FindAll("[data-adminkit-widget]").Count));
        Assert.Empty(Preferences.Rows);
    }

    [Fact]
    public void Cancelling_the_reset_keeps_the_rows_and_the_edit_mode()
    {
        Preferences.Rows.Add(new AdminDashboardPreference { WidgetId = "test.0", Hidden = true });
        var provider = Render<MudDialogProvider>();
        var dashboard = Render<Dashboard>();
        dashboard.Find(".adminkit-customize").Click();

        dashboard.Find(".adminkit-layout-reset").Click();
        provider.WaitForAssertion(() => provider.Find(".adminkit-button-quiet").Click());

        Assert.NotEmpty(Preferences.Rows);
        Assert.NotEmpty(dashboard.FindAll("[data-adminkit-layout-item]"));
    }

    [Fact]
    public void Hide_and_show_are_announced()
    {
        var dashboard = Render<Dashboard>();
        dashboard.Find(".adminkit-customize").Click();

        dashboard.FindAll(".adminkit-layout-toggle")[0].Click();
        Assert.Equal("Stock hidden", dashboard.Find("[role=status]").TextContent.Trim());
        dashboard.FindAll(".adminkit-layout-toggle")[0].Click();
        Assert.Equal("Stock shown", dashboard.Find("[role=status]").TextContent.Trim());
    }

    [Fact]
    public void When_every_widget_is_hidden_the_page_says_so_and_offers_a_way_back()
    {
        Preferences.Rows.Add(new AdminDashboardPreference { WidgetId = "test.0", Hidden = true });
        Preferences.Rows.Add(new AdminDashboardPreference { WidgetId = "test.1", Hidden = true });

        var dashboard = Render<Dashboard>();

        Assert.Contains("You hid every widget.", dashboard.Find(".adminkit-empty").TextContent, StringComparison.Ordinal);
        dashboard.Find(".adminkit-restore").Click();
        Assert.Equal(2, dashboard.FindAll("[data-adminkit-layout-item]").Count);
    }

    [Fact]
    public void Without_a_visible_widget_there_is_nothing_to_customize()
    {
        Grants.Clear(_admin);

        var dashboard = Render<Dashboard>();

        Assert.Empty(dashboard.FindAll(".adminkit-customize"));
        Assert.Contains("No widgets yet.", dashboard.Find(".adminkit-empty").TextContent, StringComparison.Ordinal);
    }
}
