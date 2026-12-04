using AdminKit.Authorization;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminRouteViewTests : ShellTestContext
{
    private readonly Guid _admin = Guid.NewGuid();

    [Fact]
    public void A_page_with_the_permission_renders_in_the_layout()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        AdminState.Set(Principals.Admin(_admin));

        var view = RenderRoute(typeof(ReadPage));

        Assert.Equal("ReadPage", view.Find(".test-page").TextContent);
        Assert.Equal("AdminKit", view.Find(".adminkit-product").TextContent.Trim());
    }

    [Fact]
    public void A_page_without_the_permission_renders_access_denied_in_the_layout()
    {
        Grants.Custom(_admin, EvaluatorKit.Write);
        AdminState.Set(Principals.Admin(_admin));

        var view = RenderRoute(typeof(ReadPage));

        Assert.Empty(view.FindAll(".test-page"));
        Assert.Single(view.FindAll(".adminkit-route-denied"));
        Assert.Equal("Access denied", view.Find("main h1").TextContent.Trim());
        Assert.Equal("You do not have the permission to open this page.", view.Find(".adminkit-access-denied").TextContent.Trim());
    }

    [Fact]
    public void A_sensitive_page_without_an_mfa_session_says_so()
    {
        Grants.Custom(_admin, EvaluatorKit.Secret);
        AdminState.Set(Principals.Admin(_admin));

        var view = RenderRoute(typeof(SecretPage));

        Assert.Empty(view.FindAll(".test-page"));
        Assert.Equal("This action needs a session with two-factor sign-in.", view.Find(".adminkit-access-denied").TextContent.Trim());
    }

    [Fact]
    public void A_page_that_breaks_a_rule_is_denied_also_for_a_super_admin()
    {
        Grants.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin);
        AdminState.Set(Principals.Admin(_admin));

        var view = RenderRoute(typeof(NoRulePage));

        Assert.Empty(view.FindAll(".test-page"));
        Assert.Single(view.FindAll(".adminkit-access-denied"));
    }

    [Fact]
    public void An_admin_that_is_not_signed_in_gets_a_full_reload_to_the_login_page()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("t/read?x=1");

        var view = RenderRoute(typeof(ReadPage));

        Assert.Empty(view.FindAll(".test-page"));
        Assert.Equal("http://localhost/login?ReturnUrl=%2Ft%2Fread%3Fx%3D1", navigation.Uri);
    }

    [Fact]
    public void The_any_admin_dashboard_opens_for_an_admin_without_roles()
    {
        AdminState.Set(Principals.Admin(_admin));

        var view = RenderRoute(typeof(Dashboard));

        Assert.Equal("Dashboard", view.Find("main h1").TextContent.Trim());
    }

    private IRenderedComponent<AdminRouteView> RenderRoute(Type page) =>
        Render<AdminRouteView>(p => p.Add(v => v.RouteData, new RouteData(page, new Dictionary<string, object?>())));
}
