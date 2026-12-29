using AdminKit.Data;
using AdminKit.Roles;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Roles;

public sealed class RoleListTests : ShellTestContext
{
    private readonly FakeRoleService _roles = new();

    public RoleListTests() => Services.AddSingleton<IAdminRoleService>(_roles);

    [Fact]
    public void Lists_every_role_with_its_source_and_counts()
    {
        var custom = Guid.NewGuid();
        _roles.Summaries.AddRange(
        [
            new(Guid.NewGuid(), "SuperAdmin", null, AdminRoleKinds.BuiltIn, 5, 1, 1, false, false),
            new(Guid.NewGuid(), "Auditor", null, AdminRoleKinds.Code, 2, 0, 1, false, false),
            new(custom, "Support", null, AdminRoleKinds.Custom, 3, 4, 2, false, false),
        ]);

        var page = Render<RoleList>();

        var rows = page.FindAll("tbody tr").Select(r => r.QuerySelectorAll("th, td").Select(c => c.TextContent.Trim()).ToArray()).ToList();
        Assert.Equal(
            [["SuperAdmin", "Built in", "5", "1"], ["Auditor", "Defined in code", "2", "0"], ["Support", "Custom", "3", "4"]],
            rows);
        Assert.Equal("roles/" + custom, page.FindAll("tbody tr a")[2].GetAttribute("href"));
        Assert.Equal("roles/new", page.Find("a[data-action='new-role']").GetAttribute("href"));
        Assert.Empty(page.FindAll(".adminkit-role-conflict"));
        Assert.Empty(page.FindAll(".adminkit-role-removed"));
    }

    [Fact]
    public void A_long_list_shows_every_role_with_no_pager()
    {
        _roles.Summaries.AddRange(Enumerable.Range(0, 130).Select(i => new AdminRoleSummary(Guid.NewGuid(), "Role" + i, null, AdminRoleKinds.Custom, 1, 0, 1, false, false)));

        var page = Render<RoleList>();

        Assert.Equal(130, page.FindAll("tbody tr").Count);
        Assert.Empty(page.FindAll(".adminkit-pager"));
    }

    [Fact]
    public void An_empty_list_shows_the_empty_text()
    {
        var page = Render<RoleList>();

        Assert.Equal("There are no roles yet.", page.Find(".adminkit-empty").TextContent.Trim());
        Assert.Empty(page.FindAll("tbody tr"));
    }

    [Fact]
    public void Warns_about_a_code_role_conflict_and_a_role_removed_from_code()
    {
        _roles.Summaries.AddRange(
        [
            new(Guid.NewGuid(), "Support", null, AdminRoleKinds.Custom, 1, 0, 1, false, true),
            new(Guid.NewGuid(), "Auditor", null, AdminRoleKinds.Code, 0, 2, 3, true, false),
        ]);

        var page = Render<RoleList>();

        Assert.Equal(
            "The custom role Support has the name of a role defined in code. The role from code is not applied until the custom role is renamed or deleted.",
            page.Find(".adminkit-role-conflict").TextContent.Trim());
        Assert.Equal(
            "The role Auditor is no longer defined in code and gives no permissions. Delete it or convert it to a custom role.",
            page.Find(".adminkit-role-removed").TextContent.Trim());
    }
}
