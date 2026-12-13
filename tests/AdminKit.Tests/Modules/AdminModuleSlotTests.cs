using AdminKit.Modules;

namespace AdminKit.Tests.Modules;

/// <summary>User tabs and dashboard widgets in the catalog: the start checks V15 to V17 and the order.</summary>
public sealed class AdminModuleSlotTests
{
    [Fact]
    public void Valid_tabs_and_widgets_give_no_error_and_are_in_the_catalog()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b
            .AddUserTab<OrdersTab>("Orders", "shop.read")
            .AddUserTab<CustomerOnlyTab>("Customer", "shop.read", userType: "customer_v2")
            .AddDashboardWidget<SalesWidget>("Sales", "shop.read")));

        Assert.Empty(catalog.Errors);
        Assert.Equal([typeof(CustomerOnlyTab), typeof(OrdersTab)], catalog.UserTabs.Select(t => t.Tab.Component));
        Assert.Equal("customer_v2", catalog.UserTabs[0].Tab.UserType);
        Assert.Equal([typeof(SalesWidget)], catalog.Widgets.Where(w => !w.Module.IsBuiltIn).Select(w => w.Widget.Component));
        Assert.All(catalog.Widgets.Where(w => !w.Module.IsBuiltIn), w => Assert.Equal("shop", w.Module.Id));
    }

    [Fact]
    public void A_tab_or_widget_may_use_a_permission_of_another_module()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddDashboardWidget<SalesWidget>("Sales", "roles.manage").AddUserTab<OrdersTab>("Orders", "roles.manage")));

        Assert.Empty(catalog.Errors);
    }

    [Fact]
    public void V15_a_tab_or_widget_permission_that_is_not_registered()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddUserTab<OrdersTab>("Orders", "shop.unknown").AddDashboardWidget<SalesWidget>("Sales", "other.read")));

        AssertError(catalog, $"Module 'shop' ({typeof(LambdaModule).FullName}): the user tab {typeof(OrdersTab).FullName} needs the permission 'shop.unknown', which is not registered.");
        AssertError(catalog, $"the dashboard widget {typeof(SalesWidget).FullName} needs the permission 'other.read', which is not registered.");
        Assert.Empty(catalog.UserTabs);
        Assert.DoesNotContain(catalog.Widgets, w => !w.Module.IsBuiltIn);
    }

    [Fact]
    public void V16_an_abstract_or_routable_component()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b
            .AddUserTab<TabPart>("Abstract", "shop.read")
            .AddDashboardWidget<SlotPart>("Abstract", "shop.read")
            .AddDashboardWidget<RoutableWidget>("Routable", "shop.read")));

        AssertError(catalog, $"the user tab {typeof(TabPart).FullName} is abstract.");
        AssertError(catalog, $"the dashboard widget {typeof(SlotPart).FullName} is abstract.");
        AssertError(catalog, $"the dashboard widget {typeof(RoutableWidget).FullName} is routable ([Route]).");
    }

    [Fact]
    public void V16_a_component_registered_twice_in_one_slot_also_by_two_modules()
    {
        var catalog = ModuleKit.Build(
            ModuleKit.Shop(b => b.AddUserTab<OrdersTab>("Orders", "shop.read").AddUserTab<OrdersTab>("Orders again", "shop.read")),
            new LambdaModule("stock", b => b.AddPermission("stock.read", "Read", AdminBuiltInRoles.None).AddDashboardWidget<SalesWidget>("Sales", "stock.read")),
            new LambdaModule("sales", b => b.AddPermission("sales.read", "Read", AdminBuiltInRoles.None).AddDashboardWidget<SalesWidget>("Sales", "sales.read")));

        AssertError(catalog, $"Module 'shop' ({typeof(LambdaModule).FullName}): the user tab {typeof(OrdersTab).FullName} is registered twice.");
        AssertError(catalog, $"Module 'sales' ({typeof(LambdaModule).FullName}): the dashboard widget {typeof(SalesWidget).FullName} is registered twice.");
        Assert.Single(catalog.UserTabs);
        Assert.Equal("stock", Assert.Single(catalog.Widgets, w => !w.Module.IsBuiltIn).Module.Id);
    }

    [Fact]
    public void V16_a_tab_component_is_a_tab_once_per_user_type()
    {
        var catalog = ModuleKit.Build(
            ModuleKit.Shop(b => b
                .AddUserTab<CustomerOnlyTab>("Customer", "shop.read", userType: "customer")
                .AddUserTab<CustomerOnlyTab>("Partner", "shop.read", userType: "partner")
                .AddUserTab<CustomerOnlyTab>("Customer again", "shop.read", userType: "customer")
                .AddUserTab<OrdersTab>("Orders", "shop.read")
                .AddUserTab<OrdersTab>("Orders for customers", "shop.read", userType: "customer")),
            new LambdaModule("stock", b => b
                .AddPermission("stock.read", "Read", AdminBuiltInRoles.None)
                .AddUserTab<NotesTab>("Partner stock", "stock.read", userType: "partner")
                .AddUserTab<NotesTab>("All stock", "stock.read")));

        AssertError(catalog, $"Module 'shop' ({typeof(LambdaModule).FullName}): the user tab {typeof(CustomerOnlyTab).FullName} is registered twice.");
        AssertError(catalog, $"Module 'shop' ({typeof(LambdaModule).FullName}): the user tab {typeof(OrdersTab).FullName} is registered twice.");
        AssertError(catalog, $"Module 'stock' ({typeof(LambdaModule).FullName}): the user tab {typeof(NotesTab).FullName} is registered twice.");
        Assert.Equal(
            [(typeof(CustomerOnlyTab), "customer"), (typeof(CustomerOnlyTab), "partner"), (typeof(NotesTab), "partner"), (typeof(OrdersTab), (string?)null)],
            catalog.UserTabs.Select(t => (t.Tab.Component, t.Tab.UserType)).OrderBy(t => t.Component.Name).ThenBy(t => t.UserType));
    }

    [Fact]
    public void V16_the_same_component_may_be_a_tab_and_a_widget()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddUserTab<OrdersTab>("Orders", "shop.read").AddDashboardWidget<OrdersTab>("Orders", "shop.read")));

        Assert.Empty(catalog.Errors);
    }

    [Theory]
    [InlineData(typeof(NoUserTab))]
    [InlineData(typeof(UserNotParameterTab))]
    [InlineData(typeof(UserWrongTypeTab))]
    public void V16_a_tab_without_a_User_parameter_of_type_AdminUserRef(Type tab)
    {
        var add = typeof(IAdminModuleBuilder).GetMethod(nameof(IAdminModuleBuilder.AddUserTab))!.MakeGenericMethod(tab);
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => add.Invoke(b, ["Tab", "shop.read", null, 0])));

        AssertError(catalog, $"the user tab {tab.FullName} has no public [Parameter] property 'User' of type {typeof(AdminUserRef).FullName}.");
        Assert.Empty(catalog.UserTabs);
    }

    [Theory]
    [InlineData(typeof(HidingUserTab), true)]
    [InlineData(typeof(InheritedUserTab), true)]
    [InlineData(typeof(HidingWrongUserTab), false)]
    public void V16_the_most_derived_User_property_decides_and_a_hidden_one_does_not_throw(Type tab, bool valid)
    {
        var add = typeof(IAdminModuleBuilder).GetMethod(nameof(IAdminModuleBuilder.AddUserTab))!.MakeGenericMethod(tab);

        var catalog = ModuleKit.Build(ModuleKit.Shop(b => add.Invoke(b, ["Tab", "shop.read", null, 0])));

        Assert.Equal(valid, catalog.Errors.Count == 0);
        Assert.Equal(valid ? 1 : 0, catalog.UserTabs.Count);
    }

    [Fact]
    public void A_widget_ID_is_the_module_ID_and_the_registration_position_and_names_no_type()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b
            .AddDashboardWidget<SalesWidget>("Sales", "shop.read", order: 5)
            .AddDashboardWidget<StockWidget>("Stock", "shop.read", order: 1)));

        Assert.Equal(["shop.1", "shop.0"], catalog.Widgets.Where(w => !w.Module.IsBuiltIn).Select(w => w.Id));
    }

    [Fact]
    public void A_widget_needs_no_User_parameter()
    {
        Assert.Empty(ModuleKit.Build(ModuleKit.Shop(b => b.AddDashboardWidget<NoUserTab>("Widget", "shop.read"))).Errors);
    }

    [Theory]
    [InlineData("Customer")]
    [InlineData("1customer")]
    [InlineData("customer-type")]
    [InlineData("")]
    public void V17_a_tab_user_type_that_breaks_the_rule(string userType)
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddUserTab<OrdersTab>("Orders", "shop.read", userType)));

        AssertError(catalog, $"the user tab {typeof(OrdersTab).FullName} has the user type '{userType}', which is not valid.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_title(string title)
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddUserTab<OrdersTab>(title, "shop.read").AddDashboardWidget<SalesWidget>(title, "shop.read")));

        AssertError(catalog, $"the user tab {typeof(OrdersTab).FullName} has no title.");
        AssertError(catalog, $"the dashboard widget {typeof(SalesWidget).FullName} has no title.");
    }

    [Fact]
    public void Tabs_and_widgets_sort_by_order_then_title_key_then_module_order()
    {
        var catalog = ModuleKit.Build(
            ModuleKit.Shop(b => b
                .AddUserTab<OrdersTab>("Same", "shop.read", order: 1)
                .AddUserTab<NotesTab>("Alpha", "shop.read", order: 1)
                .AddDashboardWidget<SalesWidget>("Same", "shop.read", order: 2)
                .AddDashboardWidget<StockWidget>("Zulu", "shop.read", order: 0)),
            new LambdaModule("crm", b => b
                .AddUserTab<CustomerOnlyTab>("Same", "shop.read", order: 1)
                .AddUserTab<SecretTab>("Last", "shop.read", order: 9)
                .AddDashboardWidget<SecretWidget>("Same", "shop.read", order: 2)));

        Assert.Empty(catalog.Errors);

        // Equal order and title: the module registered first comes first.
        Assert.Equal([typeof(NotesTab), typeof(OrdersTab), typeof(CustomerOnlyTab), typeof(SecretTab)], catalog.UserTabs.Select(t => t.Tab.Component));
        Assert.Equal([typeof(StockWidget), typeof(SalesWidget), typeof(SecretWidget)], catalog.Widgets.Where(w => !w.Module.IsBuiltIn).Select(w => w.Widget.Component));

        // The order does not depend on the registration order of the modules beyond the last key.
        var reversed = ModuleKit.Build(
            new LambdaModule("crm", b => b.AddPermission("crm.read", "Read", AdminBuiltInRoles.None).AddDashboardWidget<SecretWidget>("Same", "crm.read", order: 2)),
            ModuleKit.Shop(b => b.AddDashboardWidget<SalesWidget>("Same", "shop.read", order: 2)));
        Assert.Equal([typeof(SecretWidget), typeof(SalesWidget)], reversed.Widgets.Where(w => !w.Module.IsBuiltIn).Select(w => w.Widget.Component));
    }

    private static void AssertError(AdminModuleCatalog catalog, string expected) =>
        Assert.True(
            catalog.Errors.Any(e => e.Contains(expected, StringComparison.Ordinal)),
            $"Expected an error with: {expected}{Environment.NewLine}Errors:{Environment.NewLine}{string.Join(Environment.NewLine, catalog.Errors)}");
}
