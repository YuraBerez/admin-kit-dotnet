using System.Reflection;
using System.Text.RegularExpressions;
using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Modules;

/// <summary>The start checks V1 to V12 of the module catalog (docs/plans/modules.md, section 6).</summary>
public sealed class AdminModuleCatalogTests
{
    [Fact]
    public void A_valid_module_gives_no_error()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddMenuGroup("shop", "Shop").AddMenuItem<ShopHomePage>("Home", "shop")));

        Assert.Empty(catalog.Errors);
        Assert.Equal([ModuleKit.Pages], catalog.PageAssemblies);
        Assert.Contains(catalog.Permissions, p => p.Name == "shop.read");
    }

    [Theory]
    [InlineData("Shop")]
    [InlineData("1shop")]
    [InlineData("shop-admin")]
    [InlineData("")]
    [InlineData("abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdefg")]
    public void V1_a_module_ID_that_breaks_the_rule(string id)
    {
        var catalog = ModuleKit.Build(new LambdaModule(id));

        AssertError(catalog, $"Module '{id}' ({typeof(LambdaModule).FullName}): the module ID '{id}' is not valid");
    }

    [Fact]
    public void V1_an_ID_of_50_characters_is_valid()
    {
        Assert.Empty(ModuleKit.Build(new LambdaModule(new string('a', 50))).Errors);
    }

    [Fact]
    public void V2_two_modules_with_the_same_ID_name_both_types()
    {
        var catalog = ModuleKit.Build(new LambdaModule("shop"), new OtherShopModule());

        AssertError(catalog, $"({typeof(OtherShopModule).FullName}): the module ID 'shop' is already used by {typeof(LambdaModule).FullName}");
    }

    [Fact]
    public void V2_the_same_module_type_twice()
    {
        var catalog = ModuleKit.Build(new OtherShopModule(), new OtherShopModule());

        AssertError(catalog, $"the module ID 'shop' is already used by {typeof(OtherShopModule).FullName}");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void V3_an_empty_display_name(string displayName)
    {
        AssertError(ModuleKit.Build(new LambdaModule("shop", displayName: displayName)), "Module 'shop' (" + typeof(LambdaModule).FullName + "): DisplayName is empty.");
    }

    [Theory]
    [InlineData("roles")]
    [InlineData("users")]
    [InlineData("audit")]
    [InlineData("admin")]
    [InlineData("auth")]
    [InlineData("setup")]
    [InlineData("login")]
    [InlineData("dashboard")]
    public void V4_a_host_module_with_a_reserved_ID(string id)
    {
        AssertError(ModuleKit.Build(new LambdaModule(id)), $"the module ID '{id}' is reserved by AdminKit");
    }

    [Theory]
    [InlineData("adminkit")]
    [InlineData("adminkit_reports")]
    public void V4_a_host_module_in_the_reserved_prefix(string id)
    {
        var catalog = ModuleKit.Build(new LambdaModule(id));

        AssertError(catalog, $"the module ID '{id}' is reserved by AdminKit");
        AssertError(catalog, "Rename the module");
        AssertError(catalog, "reserved prefix 'adminkit_'");
    }

    [Theory]
    [InlineData("adminkits")]
    [InlineData("adminkitx_a")]
    [InlineData("my_adminkit")]
    [InlineData("support")]
    public void V4_an_ID_next_to_the_reserved_prefix_is_allowed(string id)
    {
        Assert.False(AdminReservedIds.IsReserved(id));
        Assert.DoesNotContain(ModuleKit.Build(new LambdaModule(id)).Errors, e => e.Contains("reserved", StringComparison.Ordinal));
    }

    [Fact]
    public void V4_a_host_permission_and_a_widget_under_a_reserved_module_ID_are_refused_with_the_module()
    {
        // The permission segment and the widget ID follow the module ID, so the module check covers both.
        var catalog = ModuleKit.Build(new LambdaModule("adminkit_x", b => b
            .AddPermission("adminkit_x.read", "Read", AdminBuiltInRoles.None)
            .AddKeyedDashboardWidget<ShopPart>("w", "Widget", "adminkit_x.read")));

        AssertError(catalog, "the module ID 'adminkit_x' is reserved by AdminKit");
    }

    [Theory]
    [InlineData("files", "AdminKit.Files")]
    [InlineData("flags", "AdminKit.FeatureFlags")]
    [InlineData("adminkit_quiz", "AdminKit.Quiz")]
    [InlineData("adminkit_challenges", "AdminKit.Challenges")]
    [InlineData("adminkit_mcp", "AdminKit.Mcp")]
    [InlineData("billing", "AdminKit.StoreBilling")]
    public void V4_a_host_module_with_the_ID_of_an_AdminKit_package(string id, string package)
    {
        var catalog = ModuleKit.Build(new LambdaModule(id));

        AssertError(catalog, $"the module ID '{id}' belongs to the AdminKit package {package}");
        AssertError(catalog, "Rename the module");
    }

    [Fact]
    public void V4_a_host_group_with_the_ID_of_an_AdminKit_package()
    {
        AssertError(ModuleKit.Build(new LambdaModule("shop", b => b.AddMenuGroup("files", "Mine"))), "the menu group ID 'files' belongs to the AdminKit package AdminKit.Files");
    }

    [Theory]
    [InlineData("adminkit")]
    [InlineData("adminkit_reports")]
    public void V4_a_host_group_in_the_reserved_prefix(string id)
    {
        AssertError(ModuleKit.Build(new LambdaModule("shop", b => b.AddMenuGroup(id, "Mine"))), $"the menu group ID '{id}' is reserved by AdminKit");
    }

    [Fact]
    public void V4_the_AdminKit_Files_module_keeps_its_own_ID_and_group()
    {
        var catalog = BuildWithFiles(null);

        Assert.DoesNotContain(catalog.Errors, e => e.Contains("reserved", StringComparison.Ordinal) || e.Contains("belongs to", StringComparison.Ordinal));
        Assert.Contains(catalog.Modules, m => m.Id == "files" && !m.IsBuiltIn);
    }

    [Fact]
    public void V4_a_host_module_files_next_to_the_AdminKit_Files_package_gets_the_package_message_and_the_duplicate_error()
    {
        var catalog = BuildWithFiles(new LambdaModule("files"));

        AssertError(catalog, "the module ID 'files' belongs to the AdminKit package AdminKit.Files");
        AssertError(catalog, "the module ID 'files' is already used by");
    }

    [Fact]
    public void The_list_of_reserved_IDs_does_not_grow_for_a_package_in_the_reserved_prefix()
    {
        Assert.Equal(
            ["admin", "admins", "audit", "auth", "billing", "dashboard", "entities", "files", "flags", "invite", "login", "logout", "profile", "roles", "settings", "setup", "system", "users"],
            AdminReservedIds.All.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("adminkit_mcp", (IReadOnlySet<string>)AdminReservedIds.All);
        Assert.True(AdminReservedIds.IsReserved("adminkit_mcp"));
        Assert.Equal("AdminKit.Mcp", AdminReservedIds.PackageOf("adminkit_mcp"));
    }

    [Fact]
    public void The_package_module_IDs_are_reserved_and_the_owner_assemblies_match_the_real_ones()
    {
        Assert.All(["files", "flags", "billing"], id => Assert.True(AdminReservedIds.All.Contains(id), id));
        Assert.True(AdminReservedIds.IsOwnPackageId(typeof(AdminKitBuilderFilesExtensions), "files"));
        Assert.True(AdminReservedIds.IsOwnPackageId(typeof(AdminKitBuilderFeatureFlagsExtensions), "flags"));
        Assert.True(AdminReservedIds.IsOwnPackageId(typeof(AdminKitBuilderStoreBillingExtensions), "billing"));
        Assert.True(AdminReservedIds.IsOwnPackageId(typeof(AdminKitBuilderQuizExtensions), "adminkit_quiz"));
        Assert.True(AdminReservedIds.IsOwnPackageId(typeof(AdminKitBuilderChallengesExtensions), "adminkit_challenges"));
        Assert.False(AdminReservedIds.IsOwnPackageId(typeof(LambdaModule), "adminkit_quiz"));
        Assert.False(AdminReservedIds.IsOwnPackageId(typeof(LambdaModule), "files"));
        Assert.False(AdminReservedIds.IsOwnPackageId(typeof(AdminKitBuilderFilesExtensions), "flags"));
    }

    private static AdminModuleCatalog BuildWithFiles(IAdminModule? host)
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        var builder = services.AddAdminKit(o => o.UseNpgsql("Host=localhost"));
        builder.AddFiles(o => o.PublicBaseUrl = "https://files.example.com");
        if (host is not null)
        {
            builder.AddModule(host);
        }

        return services.BuildServiceProvider().GetRequiredService<AdminModuleCatalog>();
    }

    [Fact]
    public void The_deprecated_AddAdminFiles_still_adds_the_Files_module()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        var builder = services.AddAdminKit(o => o.UseNpgsql("Host=localhost"));
#pragma warning disable CS0618 // The test covers the deprecated name on purpose (ADR-0020).
        builder.AddAdminFiles(o => o.PublicBaseUrl = "https://files.example.com");
#pragma warning restore CS0618

        var catalog = services.BuildServiceProvider().GetRequiredService<AdminModuleCatalog>();

        Assert.Contains(catalog.Modules, m => m.Id == "files");
    }

    [Fact]
    public void V4_a_host_module_group_with_a_reserved_ID()
    {
        AssertError(ModuleKit.Build(new LambdaModule("shop", b => b.AddMenuGroup("admin", "Mine"))), "the menu group ID 'admin' is reserved by AdminKit");
    }

    [Fact]
    public void V5_the_AdminKit_assembly_is_not_a_page_assembly()
    {
        var catalog = ModuleKit.Build(new LambdaModule("shop", b => b.AddPages(typeof(AdminModuleCatalog).Assembly)));

        AssertError(catalog, "Module 'shop' (" + typeof(LambdaModule).FullName + "): AddPages(AdminKit) is not allowed");
        Assert.Empty(catalog.PageAssemblies);
    }

    [Fact]
    public void V5_the_host_application_assembly_is_not_a_page_assembly()
    {
        var name = ModuleKit.Pages.GetName().Name!;

        var catalog = ModuleKit.Build([ModuleKit.Shop()], hostApplicationName: name);

        AssertError(catalog, $"AddPages({name}) is not allowed");
        Assert.Empty(catalog.PageAssemblies);
    }

    [Fact]
    public void V6_the_same_page_assembly_twice()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(), new LambdaModule("other", b => b.AddPages(ModuleKit.Pages)));

        AssertError(catalog, $"Module 'other' ({typeof(LambdaModule).FullName}): the page assembly {ModuleKit.Pages.GetName().Name} is already added by Module 'shop'");
        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddPages(ModuleKit.Pages))), "is already added by Module 'shop'");
    }

    [Fact]
    public void V7_a_page_assembly_without_a_routable_component()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddPages(ModuleKit.Empty)));

        AssertError(catalog, $"the page assembly {ModuleKit.Empty.GetName().Name} has no routable component");
    }

    [Fact]
    public void V8_a_route_outside_the_module_prefix()
    {
        var catalog = Pages(typeof(ShopHomePage), typeof(OutsidePrefixPage));

        AssertError(catalog, $"the page {typeof(OutsidePrefixPage).FullName} has the route '/other/page'. Every route of a module page is '/shop' or starts with '/shop/'");
        Assert.Single(catalog.Errors);
    }

    [Fact]
    public void V9_two_module_pages_with_the_same_normalized_route()
    {
        var catalog = Pages(typeof(ShopOrdersPage), typeof(ShopOrderClashPage));

        AssertError(catalog, $"The route '/SHOP/orders/{{key}}' of {typeof(ShopOrderClashPage).FullName} clashes with the route '/shop/orders/{{id:int}}' of {typeof(ShopOrdersPage).FullName}");
    }

    [Fact]
    public void V9_a_module_page_with_the_route_of_a_built_in_page()
    {
        var catalog = Pages(typeof(LoginClashPage));

        AssertError(catalog, $"The route '/login' of {typeof(LoginClashPage).FullName} clashes with the route '/login' of {typeof(Login).FullName}");
    }

    [Theory]
    [InlineData("/x/{id}", "/X/{key:int}", true)]
    [InlineData("/x/{id}", "/x/{id?}", true)]
    [InlineData("x/", "/x", true)]
    [InlineData("/x/{id}", "/x/new", false)]
    [InlineData("/x/{*rest}", "/x/{id}", false)]
    [InlineData("/x/{**rest}", "/X/{*path}", true)]
    public void V9_route_normalization(string a, string b, bool same)
    {
        Assert.Equal(same, AdminModuleCatalog.NormalizeRoute(a) == AdminModuleCatalog.NormalizeRoute(b));
    }

    [Fact]
    public void V10_a_route_under_a_reserved_path()
    {
        var catalog = Pages(typeof(ReservedPathPage));

        AssertError(catalog, $"the page {typeof(ReservedPathPage).FullName} has the route '/_blazor/page', which is under a path that AdminKit reserves");
    }

    [Fact]
    public void V11_a_menu_item_that_is_not_a_routable_page()
    {
        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddMenuItem<ShopPart>("Part"))), $"the menu item page {typeof(ShopPart).FullName} is not a routable page");
    }

    [Fact]
    public void V11_a_menu_item_page_of_another_assembly()
    {
        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddMenuItem<Dashboard>("Home"))), $"the menu item page {typeof(Dashboard).FullName} is not in a page assembly of this module");
    }

    [Fact]
    public void V11_a_menu_item_page_without_a_route_without_parameters()
    {
        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddMenuItem<ShopOrderPage>("Order"))), $"the menu item page {typeof(ShopOrderPage).FullName} has no route without parameters");
    }

    [Fact]
    public void V11_the_same_page_twice_in_the_menu()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddMenuItem<ShopHomePage>("Home").AddMenuItem<ShopHomePage>("Again")));

        AssertError(catalog, $"the page {typeof(ShopHomePage).FullName} is in the menu twice");
        Assert.Single(catalog.MenuItems, i => !i.Module.IsBuiltIn);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("shopping")]
    [InlineData("shop.")]
    [InlineData("shop.Bad")]
    [InlineData("shop.a.b")]
    public void V12_a_menu_group_ID_that_is_not_the_module_ID_or_under_it(string id)
    {
        AssertError(ModuleKit.Build(new LambdaModule("shop", b => b.AddMenuGroup(id, "Group"))), $"the menu group ID '{id}' is not valid. Use 'shop' or 'shop.<name>'");
    }

    [Fact]
    public void V12_a_group_ID_under_the_module_is_valid()
    {
        Assert.Empty(ModuleKit.Build(new LambdaModule("shop", b => b.AddMenuGroup("shop", "Shop").AddMenuGroup("shop.reports", "Reports"))).Errors);
    }

    [Fact]
    public void V12_a_duplicate_group_and_an_unknown_group()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b
            .AddMenuGroup("shop", "Shop")
            .AddMenuGroup("shop", "Shop again")
            .AddMenuItem<ShopHomePage>("Home", "shop.missing")));

        AssertError(catalog, "the menu group 'shop' is registered twice");
        AssertError(catalog, $"the menu item of {typeof(ShopHomePage).FullName} names the menu group 'shop.missing', which is not registered");
    }

    [Fact]
    public void V12_an_item_can_join_the_core_group_and_a_group_of_another_module()
    {
        var catalog = ModuleKit.Build(
            new LambdaModule("reports", b => b.AddMenuGroup("reports", "Reports")),
            ModuleKit.Shop(b => b.AddMenuItem<ShopHomePage>("Home", "admin").AddMenuItem<ShopOrdersPage>("Orders", "reports")));

        Assert.Empty(catalog.Errors);
        var shop = catalog.MenuItems.Where(i => i.Module.Id == "shop").ToList();
        Assert.Equal(["admin", "reports"], shop.Select(i => i.Item.Group));
        Assert.Equal(["shop", "shop/orders"], shop.Select(i => i.Href));
        Assert.Contains(catalog.MenuItems, i => i.Module.Id == "roles" && i.Href == "roles" && i.Item.Group == "admin");
    }

    [Fact]
    public void Several_problems_are_all_listed()
    {
        var catalog = ModuleKit.Build(new LambdaModule("Bad", displayName: ""), new LambdaModule("roles"), ModuleKit.Shop(b => b.AddMenuItem<ShopPart>("Part")));

        // Bad ID, empty name, 'roles' reserved and already used by the built-in module, item not routable.
        Assert.Equal(5, catalog.Errors.Count);
    }

    private static AdminModuleCatalog Pages(params Type[] pages) =>
        ModuleKit.Build([ModuleKit.Shop()], new Dictionary<Assembly, Type[]> { [ModuleKit.Pages] = pages });

    private static void AssertError(AdminModuleCatalog catalog, string expected) =>
        Assert.True(
            catalog.Errors.Any(e => e.Contains(expected, StringComparison.Ordinal)),
            $"Expected an error with: {expected}{Environment.NewLine}Errors:{Environment.NewLine}{string.Join(Environment.NewLine, catalog.Errors)}");
}

public sealed partial class AdminReservedIdsTests
{
    [Fact]
    public void Every_first_route_segment_of_an_AdminKit_page_that_can_be_a_module_ID_is_reserved()
    {
        var segments = AdminPageScanner.RoutableComponents(typeof(AdminModuleCatalog).Assembly)
            .SelectMany(p => p.GetCustomAttributes<Microsoft.AspNetCore.Components.RouteAttribute>())
            .Select(r => r.Template.Trim('/').Split('/')[0])
            .Where(s => ModuleId().IsMatch(s))
            .Distinct()
            .ToList();

        Assert.NotEmpty(segments);
        Assert.All(segments, s => Assert.True(AdminReservedIds.All.Contains(s), s));
    }

    [Fact]
    public void The_built_in_module_IDs_and_the_core_names_are_reserved()
    {
        Assert.All(["roles", "admins", "settings", "audit", "users", "admin", "auth", "setup"], id => Assert.True(AdminReservedIds.All.Contains(id), id));
        Assert.All(AdminBuiltInModules.Create(), m => Assert.True(AdminReservedIds.All.Contains(m.Id), m.Id));
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex ModuleId();
}
