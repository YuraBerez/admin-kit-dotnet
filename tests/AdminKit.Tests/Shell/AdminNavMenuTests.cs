using AdminKit.Shell;
using AdminKit.Tests.Authorization;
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
        Assert.Equal(["Group one", "Group two"], menu.FindAll(".mud-nav-group > button").Select(g => g.TextContent.Trim()));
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
        Assert.Equal(["Data"], menu.FindAll(".mud-nav-group > button").Select(g => g.TextContent.Trim()));
    }

    [Fact]
    public void The_roles_entry_shows_for_roles_manage_and_goes_after_a_role_change()
    {
        Grants.BuiltIn(_admin, AdminKit.Authorization.AdminBuiltInRoleIds.SuperAdmin);
        AdminState.Set(Principals.Admin(_admin, mfa: true));
        var menu = Render<AdminNavMenu>();

        Assert.Equal(["", "roles"], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));
        Assert.Equal("Administration", menu.Find(".mud-nav-group > button").TextContent.Trim());
        Assert.Equal("Roles", menu.FindAll("a.mud-nav-link")[1].TextContent.Trim());

        Grants.Clear(_admin);
        PublishRoleChange();

        menu.WaitForAssertion(() => Assert.Equal([""], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href"))));
    }
}
