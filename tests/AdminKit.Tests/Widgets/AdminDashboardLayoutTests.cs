using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using AdminKit.Tests.Shell;

namespace AdminKit.Tests.Widgets;

public sealed class AdminDashboardLayoutTests
{
    private static AdminModuleCatalog Catalog() => SlotKit.Catalog(b => b
        .AddKeyedDashboardWidget<StockWidget>("stock", "Stock", EvaluatorKit.Read)
        .AddKeyedDashboardWidget<SalesWidget>("sales", "Sales", EvaluatorKit.Read, order: 1, width: AdminWidgetWidth.Full)
        .AddDashboardWidget<ParameterWidget>("Greeting", EvaluatorKit.Read, order: 2));

    [Fact]
    public void Defaults_keep_the_order_and_width_of_the_module()
    {
        var items = AdminDashboardLayout.Arrange(Catalog().Widgets.Where(w => !w.Module.IsBuiltIn), new AdminDashboardOptions());

        Assert.Equal(["test.stock", "test.sales", "test.2"], items.Select(i => i.Entry.Id));
        Assert.Equal([AdminWidgetWidth.TwoThirds, AdminWidgetWidth.Full, AdminWidgetWidth.TwoThirds], items.Select(i => i.Width));
    }

    [Fact]
    public void The_host_can_disable_reorder_and_resize_by_ID()
    {
        var options = new AdminDashboardOptions()
            .Widget("test.stock", w => w.Order = 10)
            .Widget("test.sales", w => w.Width = AdminWidgetWidth.Third)
            .Widget("test.2", w => w.Enabled = false);

        var items = AdminDashboardLayout.Arrange(Catalog().Widgets.Where(w => !w.Module.IsBuiltIn), options);

        Assert.Equal(["test.sales", "test.stock"], items.Select(i => i.Entry.Id));
        Assert.Equal(AdminWidgetWidth.Third, items[0].Width);
    }

    [Fact]
    public void Many_Widget_calls_for_one_ID_change_the_same_settings()
    {
        var options = new AdminDashboardOptions().Widget("a.b", w => w.Order = 1).Widget("a.b", w => w.Enabled = false);

        var settings = Assert.Single(options.Widgets).Value;
        Assert.Equal(1, settings.Order);
        Assert.False(settings.Enabled);
    }

    [Fact]
    public void Default_options_are_valid()
    {
        Assert.Empty(AdminDashboardLayout.Validate(new AdminDashboardOptions(), Catalog()));
    }

    [Fact]
    public void An_unknown_widget_ID_lists_the_known_IDs()
    {
        var error = Assert.Single(AdminDashboardLayout.Validate(new AdminDashboardOptions().Widget("test.nope", w => w.Enabled = false), Catalog()));

        Assert.Contains("'test.nope') names no widget", error, StringComparison.Ordinal);
        Assert.Contains("test.2, test.sales, test.stock", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Nowhere/Land")]
    [InlineData("")]
    public void A_time_zone_that_the_system_does_not_know_is_an_error(string zone)
    {
        var error = Assert.Single(AdminDashboardLayout.Validate(new AdminDashboardOptions { TimeZone = zone }, Catalog()));

        Assert.Contains("Dashboard.TimeZone", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(30, false)]
    [InlineData(60, true)]
    [InlineData(300, true)]
    [InlineData(301, false)]
    public void The_cache_duration_is_1_to_5_minutes(int seconds, bool valid)
    {
        var errors = AdminDashboardLayout.Validate(new AdminDashboardOptions { CacheDuration = TimeSpan.FromSeconds(seconds) }, Catalog());

        Assert.Equal(valid, !errors.Any());
    }

    [Fact]
    public void A_parameter_name_without_a_Parameter_property_is_an_error_and_a_match_has_no_case()
    {
        var options = new AdminDashboardOptions().Widget("test.2", w =>
        {
            w.Parameters["GREETING"] = "Hi";
            w.Parameters["Missing"] = 1;
        });

        var error = Assert.Single(AdminDashboardLayout.Validate(options, Catalog()));

        Assert.Contains("'Missing'", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_width_that_is_not_defined_is_an_error()
    {
        var error = Assert.Single(AdminDashboardLayout.Validate(new AdminDashboardOptions().Widget("test.stock", w => w.Width = (AdminWidgetWidth)9), Catalog()));

        Assert.Contains("width 9", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_widget_key_must_match_the_pattern_and_be_unique_in_its_module()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b
            .AddKeyedDashboardWidget<SalesWidget>("Bad Key", "Sales", "shop.read")
            .AddKeyedDashboardWidget<StockWidget>("ok", "Stock", "shop.read")
            .AddKeyedDashboardWidget<SecretWidget>("ok", "Secret", "shop.read")
            .AddKeyedDashboardWidget<ThrowingWidget>("wide", "Wide", "shop.read", width: (AdminWidgetWidth)0)));

        Assert.Contains(catalog.Errors, e => e.Contains("has the key 'Bad Key', which is not valid", StringComparison.Ordinal));
        Assert.Contains(catalog.Errors, e => e.Contains("has the key 'ok', which another widget of the module already has", StringComparison.Ordinal));
        Assert.Contains(catalog.Errors, e => e.Contains("has the width 0", StringComparison.Ordinal));
        Assert.Equal(["shop.ok"], catalog.Widgets.Where(w => !w.Module.IsBuiltIn).Select(w => w.Id));
    }

    [Fact]
    public void A_key_may_repeat_in_two_modules()
    {
        var catalog = ModuleKit.Build(
            new LambdaModule("one", b => b.AddPermission("one.read", "Read", AdminBuiltInRoles.None).AddKeyedDashboardWidget<SalesWidget>("total", "Sales", "one.read")),
            new LambdaModule("two", b => b.AddPermission("two.read", "Read", AdminBuiltInRoles.None).AddKeyedDashboardWidget<StockWidget>("total", "Stock", "two.read")));

        Assert.Empty(catalog.Errors);
        Assert.Equal(["one.total", "two.total"], catalog.Widgets.Where(w => !w.Module.IsBuiltIn).Select(w => w.Id).Order(StringComparer.Ordinal));
    }
}
