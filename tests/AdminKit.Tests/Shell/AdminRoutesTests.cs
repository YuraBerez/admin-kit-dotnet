using System.Security.Claims;
using AdminKit.Shell;
using AdminKit.Tests.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminRoutesTests : ShellTestContext
{
    [Fact]
    public void The_admin_tree_gets_the_admin_state_and_not_the_host_provider_state()
    {
        // A host Blazor app with its own provider and AddCascadingAuthenticationState().
        Services.AddCascadingAuthenticationState();
        Services.AddSingleton<AuthenticationStateProvider>(new HostProvider());
        AdminState.Set(AdminContextTests.Admin("a-1", "Ada Admin"));

        var routes = Render<AdminRoutes>();

        Assert.Equal("Ada Admin", routes.Find(".adminkit-user").TextContent.Trim());
        Assert.DoesNotContain("Host user", routes.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void The_start_page_is_the_dashboard_in_the_admin_layout()
    {
        AdminState.Set(AdminContextTests.Admin("a-1", "Ada Admin"));

        var routes = Render<AdminRoutes>();

        Assert.Equal("AdminKit", routes.Find(".adminkit-product").TextContent.Trim());
        Assert.Single(routes.FindAll("a.mud-nav-link"));
        Assert.Equal("Dashboard", routes.Find("main h1").TextContent.Trim());
    }

    [Fact]
    public void An_unknown_route_renders_the_not_found_page_in_the_shell()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("nope");

        var routes = Render<AdminRoutes>();

        Assert.Equal("Page not found", routes.Find("main h1").TextContent.Trim());
        Assert.Equal("AdminKit", routes.Find(".adminkit-product").TextContent.Trim());
    }

    [Fact]
    public void An_anonymous_user_gets_no_menu()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("nope");

        var routes = Render<AdminRoutes>();

        Assert.Empty(routes.FindAll(".mud-drawer"));
        Assert.Empty(routes.FindAll("a.mud-nav-link"));
        Assert.Empty(routes.FindAll("button[aria-label]:not([data-adminkit-theme])"));
        Assert.Equal("Page not found", routes.Find("main h1").TextContent.Trim());
    }

    private sealed class HostProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
                new ClaimsIdentity([new Claim(ClaimTypes.Name, "Host user")], "Host"))));
    }
}
