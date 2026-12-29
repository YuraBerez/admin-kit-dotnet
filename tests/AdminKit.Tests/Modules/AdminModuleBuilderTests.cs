using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.Tests.Modules;

public sealed class AdminModuleBuilderTests
{
    [Fact]
    public void AddModule_calls_Configure_exactly_once_at_once()
    {
        var module = new LambdaModule("shop");
        var builder = AdminKit();

        builder.AddModule(module);

        Assert.Equal(1, module.Calls);
        using var provider = builder.Services.BuildServiceProvider();
        _ = provider.GetRequiredService<AdminModuleCatalog>();
        Assert.Equal(1, module.Calls);
    }

    [Fact]
    public void AddModule_of_a_type_creates_and_configures_it()
    {
        var builder = AdminKit().AddModule<OtherShopModule>();

        using var provider = builder.Services.BuildServiceProvider();
        Assert.Contains(provider.GetRequiredService<AdminModuleCatalog>().Modules, m => m.Type == typeof(OtherShopModule) && !m.IsBuiltIn);
    }

    [Fact]
    public void The_builder_records_every_definition_of_the_module()
    {
        LambdaModule module = new("shop", b => b
            .UseStrings<AdminKitStrings>()
            .AddPermission("shop.orders.read", "Read orders", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager)
            .AddPermission("shop.orders.refund", "Refund orders", AdminBuiltInRoles.None, sensitive: true)
            .AddPages(ModuleKit.Pages)
            .AddMenuGroup("shop", "Shop", "icon", 5)
            .AddMenuItem<ShopHomePage>("Home", "shop", "home-icon", 2)
            .AddUserTab<OrdersTab>("Orders", "shop.orders.read", "customer", 3)
            .AddDashboardWidget<SalesWidget>("Sales", "shop.orders.read", 4));
        var set = new AdminModuleSet(new ServiceCollection());

        var entry = set.Add(module);

        Assert.Equal("shop", module.Builder!.ModuleId);
        Assert.Equal(typeof(AdminKitStrings), entry.Strings);
        Assert.Equal(
            [
                new AdminPermissionDefinition("shop.orders.read", "shop", "Read orders", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager),
                new AdminPermissionDefinition("shop.orders.refund", "shop", "Refund orders", AdminBuiltInRoles.None, Sensitive: true),
            ],
            entry.Permissions);
        Assert.Equal([ModuleKit.Pages], entry.PageAssemblies);
        Assert.Equal([new AdminMenuGroupDefinition("shop", "Shop", "icon", 5, "shop")], entry.MenuGroups);
        Assert.Equal([new AdminMenuItemDefinition(typeof(ShopHomePage), "Home", "shop", "home-icon", 2, "shop")], entry.MenuItems);
        Assert.Equal([new AdminUserTabDefinition(typeof(OrdersTab), "Orders", "shop.orders.read", "customer", 3, "shop")], entry.UserTabs);
        Assert.Equal([new AdminWidgetDefinition(typeof(SalesWidget), "Sales", "shop.orders.read", 4, "shop")], entry.Widgets);
    }

    [Fact]
    public void Configure_adds_services_to_the_host_services()
    {
        var builder = AdminKit().AddModule(new LambdaModule("shop", b => b.Services.AddSingleton<ShopService>()));

        using var provider = builder.Services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<ShopService>());
    }

    [Fact]
    public void A_builder_used_after_Configure_returned_throws()
    {
        var module = new LambdaModule("shop");
        AdminKit().AddModule(module);

        Assert.Throws<InvalidOperationException>(() => module.Builder!.AddPermission("shop.read", "Read", AdminBuiltInRoles.None));
        Assert.Throws<InvalidOperationException>(() => module.Builder!.AddPages(ModuleKit.Pages));
        Assert.Throws<InvalidOperationException>(() => module.Builder!.Services);
        Assert.Throws<InvalidOperationException>(() => module.Builder!.UseStrings<AdminKitStrings>());
        Assert.Throws<InvalidOperationException>(() => module.Builder!.AddUserTab<OrdersTab>("Orders", "shop.read"));
        Assert.Throws<InvalidOperationException>(() => module.Builder!.AddDashboardWidget<SalesWidget>("Sales", "shop.read"));
    }

    [Fact]
    public void A_null_argument_throws_at_once()
    {
        // Inside Configure it stops AddModule as every exception of Configure does: the original is the inner exception.
        Assert.Throws<ArgumentNullException>(() => AdminKit().AddModule(null!));
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddPermission(null!, "x", AdminBuiltInRoles.None)))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddPermission("shop.read", null!, AdminBuiltInRoles.None)))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddPages(null!)))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddMenuGroup(null!, "x")))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddMenuGroup("shop", null!)))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddMenuItem<ShopHomePage>(null!)))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddUserTab<OrdersTab>(null!, "shop.read")))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddUserTab<OrdersTab>("Orders", null!)))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddDashboardWidget<SalesWidget>(null!, "shop.read")))).InnerException);
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", b => b.AddDashboardWidget<SalesWidget>("Sales", null!)))).InnerException);
    }

    [Fact]
    public void An_exception_from_Configure_names_the_module_and_keeps_the_original()
    {
        var original = new FormatException("bad setting");

        var ex = Assert.Throws<InvalidOperationException>(() => AdminKit().AddModule(new LambdaModule("shop", _ => throw original)));

        Assert.Contains("'shop'", ex.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(LambdaModule).FullName!, ex.Message, StringComparison.Ordinal);
        Assert.Same(original, ex.InnerException);
    }

    [Fact]
    public void AddModule_after_the_catalog_is_built_throws()
    {
        var builder = AdminKit();
        using var provider = builder.Services.BuildServiceProvider();
        _ = provider.GetRequiredService<AdminModuleCatalog>();

        var ex = Assert.Throws<InvalidOperationException>(() => builder.AddModule(new LambdaModule("late")));

        Assert.Contains("after the service provider was built", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Built_in_modules_come_first_in_a_fixed_order_then_host_modules_in_call_order()
    {
        var builder = AdminKit().AddModule(new LambdaModule("zeta")).AddModule(new LambdaModule("alpha"));

        using var provider = builder.Services.BuildServiceProvider();
        var modules = provider.GetRequiredService<AdminModuleCatalog>().Modules;

        Assert.Equal(["roles", "admins", "settings", "audit", "users", "entities", "system", "zeta", "alpha"], modules.Select(m => m.Id));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8], modules.Select(m => m.Order));
        Assert.All(modules.Take(7), m => Assert.True(m.IsBuiltIn));
        Assert.All(modules.Skip(7), m => Assert.False(m.IsBuiltIn));
    }

    [Fact]
    public void The_built_in_modules_register_exactly_the_merged_permission_set()
    {
        Assert.Equal(
            [
                new AdminPermissionDefinition(AdminKitPermissions.RolesManage, "roles", "PermissionRolesManage", Sensitive: true, SuperAdminOnly: true),
                new AdminPermissionDefinition(AdminKitPermissions.AdminsManage, "admins", "PermissionAdminsManage", Sensitive: true, SuperAdminOnly: true),
                new AdminPermissionDefinition(AdminKitPermissions.SettingsManage, "settings", "PermissionSettingsManage", Sensitive: true, SuperAdminOnly: true),
                new AdminPermissionDefinition(AdminKitPermissions.AuditRead, "audit", "PermissionAuditRead", AdminBuiltInRoles.Admin, Sensitive: true),
                new AdminPermissionDefinition(AdminKitPermissions.SystemHealth, "system", "PermissionSystemHealth", AdminBuiltInRoles.Admin, Sensitive: true),
            ],
            AdminBuiltInModules.Permissions);

        using var provider = AdminKit().Services.BuildServiceProvider();
        var registry = provider.GetRequiredService<AdminPermissionRegistry>();
        Assert.Equal(AdminBuiltInModules.Permissions.Select(p => p.Name).Order(), registry.Permissions.Keys.Order());
        Assert.All(provider.GetRequiredService<AdminModuleCatalog>().Modules, m => Assert.Equal(typeof(AdminKitStrings), m.Strings));
    }

    [Fact]
    public void The_registry_and_the_menu_read_the_catalog()
    {
        var builder = AdminKit().AddModule(ModuleKit.Shop(b => b
            .AddPermission("shop.secret", "Secret", AdminBuiltInRoles.None, sensitive: true)
            .AddMenuGroup("shop", "Shop")
            .AddMenuItem<ShopHomePage>("Home", "shop")));

        using var provider = builder.Services.BuildServiceProvider();
        var registry = provider.GetRequiredService<AdminPermissionRegistry>();
        var menu = provider.GetRequiredService<AdminMenu>();

        Assert.Equal(typeof(ShopHomePage).Assembly, registry.PageAssemblies[1]);
        Assert.NotNull(registry.Find("shop.read"));
        Assert.True(registry.Find("shop.secret")!.Sensitive);
        Assert.Contains(menu.Groups, g => g.Title == "Shop" && g.Items.Single().Href == "shop");
    }

    private static AdminKitBuilder AdminKit()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        return services.AddAdminKit(o => o.UsePostgreSql("Host=localhost"));
    }

    private sealed class ShopService;
}
