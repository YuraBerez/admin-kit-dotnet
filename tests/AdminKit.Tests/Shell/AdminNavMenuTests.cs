using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminNavMenuTests : ShellTestContext
{
    private readonly Guid _admin = Guid.NewGuid();

    public AdminNavMenuTests() => AdminState.Set(Principals.Admin(_admin));

    [Fact]
    public void The_default_menu_has_the_dashboard_at_the_prefix_root()
    {
        var menu = Render<AdminNavMenu>();

        var link = Assert.Single(menu.FindAll("a.mud-nav-link"));
        Assert.Equal(string.Empty, link.GetAttribute("href"));
        Assert.Equal("Dashboard", link.TextContent.Trim());
    }

    [Fact]
    public void Renders_ungrouped_items_first_then_the_groups_in_order()
    {
        Services.AddSingleton(new AdminMenu(
        [
            new AdminMenuItem("Second", "b", "icon", typeof(Dashboard), Order: 2),
            new AdminMenuItem("Group two item", "x", "icon", typeof(Dashboard), Group: "Group two", Order: 5),
            new AdminMenuItem("First", "a", "icon", typeof(Dashboard), Order: 1),
            new AdminMenuItem("Group one second", "z", "icon", typeof(Dashboard), Group: "Group one", Order: 4),
            new AdminMenuItem("Group one first", "y", "icon", typeof(Dashboard), Group: "Group one", Order: 3),
        ]));

        var menu = Render<AdminNavMenu>();

        Assert.Equal(["a", "b", "y", "z", "x"], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));
        Assert.Equal(["Group one", "Group two"], menu.FindAll(".adminkit-nav-group-title").Select(g => g.TextContent.Trim()));
    }

    [Fact]
    public void An_item_whose_page_the_admin_may_not_open_is_hidden_and_an_empty_group_too()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        Services.AddSingleton(new AdminMenu(
        [
            new AdminMenuItem("Read", "t/read", "icon", typeof(ReadPage), Group: "Data"),
            new AdminMenuItem("Secret", "t/secret", "icon", typeof(SecretPage), Group: "Data"),
            new AdminMenuItem("Bad", "t/none", "icon", typeof(NoRulePage)),
            new AdminMenuItem("Other secret", "t/secret2", "icon", typeof(SecretPage), Group: "Hidden"),
        ]));

        var menu = Render<AdminNavMenu>();

        Assert.Equal(["t/read"], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));
        Assert.Equal(["Data"], menu.FindAll(".adminkit-nav-group-title").Select(g => g.TextContent.Trim()));
    }

    [Fact]
    public void The_admins_roles_and_audit_entries_show_for_a_SuperAdmin_and_go_after_a_role_change()
    {
        Grants.BuiltIn(_admin, AdminKit.Authorization.AdminBuiltInRoleIds.SuperAdmin);
        AdminState.Set(Principals.Admin(_admin, mfa: true));
        var menu = Render<AdminNavMenu>();

        Assert.Equal(["", "admins", "roles", "audit"], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));
        Assert.Equal("Administration", menu.Find(".adminkit-nav-group-title").TextContent.Trim());
        Assert.Equal(["Admins", "Roles", "Audit log"], menu.FindAll("a.mud-nav-link").Skip(1).Select(a => a.TextContent.Trim()));

        Grants.Clear(_admin);
        PublishRoleChange();

        menu.WaitForAssertion(() => Assert.Equal([""], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href"))));
    }

    [Fact]
    public void The_audit_entry_shows_for_the_built_in_role_Admin_with_mfa_only()
    {
        Grants.BuiltIn(_admin, AdminKit.Authorization.AdminBuiltInRoleIds.Admin);
        AdminState.Set(Principals.Admin(_admin, mfa: true));

        Assert.Equal(["", "audit"], Render<AdminNavMenu>().FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));

        AdminState.Set(Principals.Admin(_admin, mfa: false));
        Assert.Equal([""], Render<AdminNavMenu>().FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Module_items_show_with_the_page_permission_and_an_empty_module_group_is_hidden()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        Services.AddSingleton(AdminMenu.Create(ModuleKit.Build(ModuleKit.Shop(b => b
            .AddMenuGroup("shop", "Shop")
            .AddMenuGroup("shop.secret", "Secret things")
            .AddMenuItem<ShopHomePage>("Home", "shop")
            .AddMenuItem<ShopOrdersPage>("Orders")
            .AddMenuItem<ShopNewOrderPage>("New order", "shop.secret")))));

        var menu = Render<AdminNavMenu>();

        Assert.Equal(["", "shop/orders", "shop"], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));
        Assert.Equal(["Shop"], menu.FindAll(".adminkit-nav-group-title").Select(g => g.TextContent.Trim()));
    }

    [Fact]
    public void Module_titles_are_keys_of_the_module_strings_and_plain_text_without_strings()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        Services.AddSingleton(AdminMenu.Create(ModuleKit.Build(
            ModuleKit.Shop(b => b.UseStrings<AdminKitStrings>().AddMenuGroup("shop", "MenuAdministration").AddMenuItem<ShopHomePage>("NoSuchKey", "shop")),
            new LambdaModule("plain", b => b.AddMenuGroup("plain", "MenuAdministration")))));

        var menu = Render<AdminNavMenu>();

        Assert.Equal(["Administration"], menu.FindAll(".adminkit-nav-group-title").Select(g => g.TextContent.Trim()));
        Assert.Contains("NoSuchKey", menu.FindAll("a.mud-nav-link").Select(a => a.TextContent.Trim()));
    }
}

public sealed class AdminMenuTests
{
    [Fact]
    public void Groups_sort_by_order_then_title_then_module_order_and_items_the_same_way()
    {
        var catalog = ModuleKit.Build(
            new LambdaModule("zeta", b => b.AddMenuGroup("zeta", "Same", order: 1)),
            ModuleKit.Shop(b => b
                .AddMenuGroup("shop", "Same", order: 1)
                .AddMenuGroup("shop.first", "Later title", order: 0)
                .AddMenuItem<ShopOrdersPage>("Orders", "shop.first")
                .AddMenuItem<ShopHomePage>("Same", "shop")
                .AddMenuItem<ShopNewOrderPage>("A first", "zeta")));

        var menu = AdminMenu.Create(catalog);

        // Top level (dashboard), then order 0, then the two "Same" groups by module order (zeta was added
        // first), then the core group Administration (order 1000, the built-in roles item).
        Assert.Equal([null, "Later title", "Same", "Same", "MenuAdministration"], menu.Groups.Select(g => g.Title));
        Assert.Equal(["shop/orders"], menu.Groups[1].Items.Select(i => i.Href));
        Assert.Equal(["shop/orders/new"], menu.Groups[2].Items.Select(i => i.Href));
        Assert.Equal(["shop"], menu.Groups[3].Items.Select(i => i.Href));
        Assert.Null(menu.Groups[2].Items[0].Strings);
    }

    [Fact]
    public void The_core_group_Administration_uses_the_AdminKit_strings_and_comes_after_module_groups()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddMenuGroup("shop", "Shop", order: 999).AddMenuItem<ShopHomePage>("Home", "shop").AddMenuItem<ShopOrdersPage>("Orders", "admin")));

        var menu = AdminMenu.Create(catalog);

        Assert.Equal([null, "Shop", "MenuAdministration"], menu.Groups.Select(g => g.Title));
        Assert.Equal(typeof(AdminKitStrings), menu.Groups[2].Strings);
        Assert.Equal(["shop/orders", "admins", "roles", "audit"], menu.Groups[2].Items.Select(i => i.Href));
    }
}
