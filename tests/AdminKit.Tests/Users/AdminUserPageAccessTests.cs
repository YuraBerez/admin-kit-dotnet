using AdminKit.Authorization;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Users;

public sealed class AdminUserPageAccessTests
{
    private readonly Guid _admin = Guid.NewGuid();
    private readonly EvaluatorKit _kit = new(UserShellContext.Registry());

    [Fact]
    public void The_users_list_page_has_the_per_type_rule()
    {
        var rule = _kit.Registry.Pages[typeof(UserList)];

        Assert.Equal(AdminPageAccess.UserType, rule.Access);
        Assert.Equal("read", rule.UserTypeVerb);
        Assert.Null(rule.Permission);
        Assert.Empty(_kit.Registry.Errors);
    }

    [Fact]
    public async Task The_check_without_route_values_denies_a_per_type_page_even_for_a_SuperAdmin()
    {
        // Fail closed: a caller that forgets the route values never opens a per-type page.
        _kit.Store.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin);

        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.Evaluator.CheckPageAsync(Principals.Admin(_admin, mfa: true), true, typeof(UserList), CancellationToken.None));
    }

    [Fact]
    public async Task The_check_with_route_values_needs_the_permission_of_that_type()
    {
        _kit.Store.Custom(_admin, "users.customer.read");
        var admin = Principals.Admin(_admin);

        Assert.True((await Check(admin, "customer")).IsAllowed);
        Assert.Equal(AdminPageDecision.From(AdminForbiddenReason.MissingPermission), await Check(admin, "partner"));
    }

    [Fact]
    public async Task A_missing_unknown_or_other_case_type_is_not_found_and_the_store_is_never_asked()
    {
        _kit.Store.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin);
        var admin = Principals.Admin(_admin, mfa: true);

        Assert.Equal(AdminPageDecision.NotFound, await Check(admin, "Customer"));
        Assert.Equal(AdminPageDecision.NotFound, await Check(admin, "CUSTOMER"));
        Assert.Equal(AdminPageDecision.NotFound, await Check(admin, "customer "));
        Assert.Equal(AdminPageDecision.NotFound, await Check(admin, "vendor"));
        Assert.Equal(AdminPageDecision.NotFound, await Check(admin, 42));
        Assert.Equal(AdminPageDecision.NotFound, await _kit.Evaluator.CheckPageAsync(admin, true, typeof(UserList), new Dictionary<string, object?>(), CancellationToken.None));
    }

    [Fact]
    public async Task An_anonymous_user_is_not_signed_in_before_the_type_is_looked_up()
    {
        Assert.Equal(AdminPageDecision.From(AdminForbiddenReason.NotSignedIn), await Check(Principals.Anonymous(), "vendor"));
        Assert.Equal(AdminPageDecision.From(AdminForbiddenReason.NotSignedIn), await Check(Principals.Host(_admin), "customer"));
    }

    [Fact]
    public async Task The_permission_is_built_from_the_registered_key()
    {
        // A grant on a name that only differs in case from the route text never counts.
        _kit.Store.Custom(_admin, "users.customer.read");

        Assert.Equal(AdminPageDecision.NotFound, await Check(Principals.Admin(_admin), "Customer"));
        Assert.True((await Check(Principals.Admin(_admin), "customer")).IsAllowed);
    }

    [Fact]
    public async Task Other_pages_give_the_same_answer_with_or_without_route_values()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);
        var admin = Principals.Admin(_admin);

        Assert.True((await _kit.Evaluator.CheckPageAsync(admin, false, typeof(ReadPage), new Dictionary<string, object?>(), CancellationToken.None)).IsAllowed);
        Assert.Equal(AdminPageDecision.From(AdminForbiddenReason.MissingPermission), await _kit.Evaluator.CheckPageAsync(admin, false, typeof(SecretPage), new Dictionary<string, object?> { ["type"] = "customer" }, CancellationToken.None));
    }

    [Fact]
    public void A_page_with_the_per_type_attribute_and_a_route_without_type_breaks_a_rule()
    {
        var errors = new List<string>();

        Assert.Null(AdminPageScanner.Read(typeof(NoTypeRoutePage), _ => null, errors));
        Assert.Contains(errors, e => e.Contains("has no parameter {type}", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Only AdminKit's own pages can use it", StringComparison.Ordinal));
    }

    [Fact]
    public void A_page_with_the_per_type_attribute_and_another_rule_breaks_a_rule()
    {
        var errors = new List<string>();

        Assert.Null(AdminPageScanner.Read(typeof(TwoRulesPage), _ => new AdminPermissionDefinition("test.read", "test", "x"), errors));
        Assert.Contains(errors, e => e.Contains("more than one", StringComparison.Ordinal));
    }

    private Task<AdminPageDecision> Check(System.Security.Claims.ClaimsPrincipal user, object type) =>
        _kit.Evaluator.CheckPageAsync(user, false, typeof(UserList), new Dictionary<string, object?> { ["type"] = type }, CancellationToken.None);

    [Route("/users/all")]
    [AdminUserTypePermission("read")]
    private sealed class NoTypeRoutePage : ComponentBase;

    [Route("/users/{type}/x")]
    [AdminUserTypePermission("read")]
    [AdminPermission("test.read")]
    private sealed class TwoRulesPage : ComponentBase;
}

public sealed class AdminUserRouteViewTests : UserShellContext
{
    private readonly Guid _admin = Guid.NewGuid();

    [Fact]
    public void The_list_of_a_type_renders_with_the_permission_of_that_type()
    {
        Grants.Custom(_admin, "users.customer.read");
        AdminState.Set(Principals.Admin(_admin));

        var view = RenderRoute("customer");

        Assert.Equal("Customers", view.Find("main h1").TextContent.Trim());
        Assert.Empty(view.FindAll(".adminkit-route-denied"));
        Assert.Equal("customer", Assert.Single(UserService.Searches).Type);
    }

    [Fact]
    public void The_permission_of_another_type_shows_access_denied_and_reads_no_user()
    {
        Grants.Custom(_admin, "users.partner.read");
        AdminState.Set(Principals.Admin(_admin));

        var view = RenderRoute("customer");

        Assert.Single(view.FindAll(".adminkit-route-denied"));
        Assert.Empty(UserService.Searches);
    }

    [Theory]
    [InlineData("vendor")]
    [InlineData("Customer")]
    public void An_unknown_type_or_one_in_another_case_shows_not_found_and_reads_no_user(string type)
    {
        Grants.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin);
        AdminState.Set(Principals.Admin(_admin, mfa: true));

        var view = RenderRoute(type);

        Assert.Single(view.FindAll(".adminkit-route-not-found"));
        Assert.Empty(view.FindAll("table"));
        Assert.Empty(UserService.Searches);
    }

    [Fact]
    public void A_role_change_that_removes_the_type_permission_shows_access_denied()
    {
        Grants.Custom(_admin, "users.customer.read");
        AdminState.Set(Principals.Admin(_admin));
        var view = RenderRoute("customer");

        Grants.Clear(_admin);
        PublishRoleChange();

        view.WaitForAssertion(() => Assert.Single(view.FindAll(".adminkit-route-denied")));
    }

    [Fact]
    public void The_menu_shows_the_link_of_a_type_only_with_its_read_permission()
    {
        Services.AddSingleton(AdminKit.Shell.AdminMenu.Create(MenuCatalog()));
        Grants.Custom(_admin, "users.customer.read");
        AdminState.Set(Principals.Admin(_admin));

        var menu = Render<AdminNavMenu>();

        Assert.Equal(["", "users/customer"], menu.FindAll("a.mud-nav-link").Select(a => a.GetAttribute("href")));
        Assert.Contains("Customers", menu.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Partners", menu.Markup, StringComparison.Ordinal);
    }

    private static AdminKit.Modules.AdminModuleCatalog MenuCatalog()
    {
        var set = new AdminKit.Modules.AdminModuleSet(new ServiceCollection());
        foreach (var module in AdminKit.Modules.AdminBuiltInModules.Create())
        {
            set.Add(module, isBuiltIn: true);
        }

        set.AddUserType(AdminKit.Users.AdminUserType.Create("customer", typeof(AdminKit.TestModule.FakeUserStore), new AdminUserTypeOptions { DisplayName = "Customers" }));
        set.AddUserType(AdminKit.Users.AdminUserType.Create("partner", typeof(AdminKit.TestModule.ReadOnlyUserStore), new AdminUserTypeOptions { DisplayName = "Partners" }));
        return AdminKit.Modules.AdminModuleCatalog.Build(set.Freeze(), null);
    }

    private IRenderedComponent<AdminRouteView> RenderRoute(string type) =>
        Render<AdminRouteView>(p => p.Add(v => v.RouteData, new RouteData(typeof(UserList), new Dictionary<string, object?> { ["type"] = type })));
}
