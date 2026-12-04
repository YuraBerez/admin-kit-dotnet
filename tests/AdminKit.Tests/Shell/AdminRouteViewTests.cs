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
    public void A_sensitive_page_without_an_mfa_session_goes_to_the_step_up_page_and_back()
    {
        Grants.Custom(_admin, EvaluatorKit.Secret);
        AdminState.Set(Principals.Admin(_admin));
        var navigation = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        navigation.NavigateTo("module/secret?tab=2");

        var view = RenderRoute(typeof(SecretPage));

        Assert.Empty(view.FindAll(".test-page"));
        Assert.Empty(view.FindAll(".adminkit-access-denied"));
        Assert.EndsWith("/step-up?ReturnUrl=" + Uri.EscapeDataString("/module/secret?tab=2"), navigation.Uri, StringComparison.Ordinal);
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

    [Fact]
    public void A_page_that_is_no_longer_allowed_after_a_role_change_shows_access_denied()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        AdminState.Set(Principals.Admin(_admin));
        var view = RenderRoute(typeof(ReadPage));
        Assert.Single(view.FindAll(".test-page"));

        Grants.Clear(_admin);
        PublishRoleChange();

        view.WaitForAssertion(() => Assert.Single(view.FindAll(".adminkit-route-denied")));
        Assert.Empty(view.FindAll(".test-page"));
    }

    [Fact]
    public void A_page_that_is_still_allowed_after_a_role_change_is_not_rendered_again()
    {
        Grants.Custom(_admin, EvaluatorKit.Read, EvaluatorKit.Write);
        AdminState.Set(Principals.Admin(_admin));
        var view = RenderRoute(typeof(ReadPage));
        var renders = view.RenderCount;

        PublishRoleChange();

        view.WaitForAssertion(() => Assert.True(Grants.Reads >= 2));
        Assert.Equal(renders, view.RenderCount);
        Assert.Single(view.FindAll(".test-page"));
    }

    [Fact]
    public void A_check_request_after_a_denied_action_reads_the_database_and_not_the_cache()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        AdminState.Set(Principals.Admin(_admin));
        var view = RenderRoute(typeof(ReadPage));

        // Another instance removed the permission: the cache here still allows the page.
        Grants.Clear(_admin);
        Services.GetRequiredService<AdminPageCheck>().Request();

        view.WaitForAssertion(() => Assert.Single(view.FindAll(".adminkit-route-denied")));
    }

    private IRenderedComponent<AdminRouteView> RenderRoute(Type page) =>
        Render<AdminRouteView>(p => p.Add(v => v.RouteData, new RouteData(page, new Dictionary<string, object?>())));
}
