using AdminKit.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminNavMenuTests : ShellTestContext
{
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
            new AdminMenuItem("Second", "b", "icon", Order: 2),
            new AdminMenuItem("Group two item", "x", "icon", Group: "Group two", Order: 5),
            new AdminMenuItem("First", "a", "icon", Order: 1),
            new AdminMenuItem("Group one second", "z", "icon", Group: "Group one", Order: 4),
            new AdminMenuItem("Group one first", "y", "icon", Group: "Group one", Order: 3),
        ]));

        var menu = Render<AdminNavMenu>();

        Assert.Equal(["a", "b", "y", "z", "x"], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));
        Assert.Equal(["Group one", "Group two"], menu.FindAll(".mud-nav-group > button").Select(g => g.TextContent.Trim()));
    }
}
