using System.Security.Claims;
using AdminKit.Security;
using AdminKit.Shell;
using AdminKit.Tests.Security;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminRoutesTests : BunitContext
{
    [Fact]
    public void The_admin_tree_gets_the_admin_state_and_not_the_host_provider_state()
    {
        // A host Blazor app with its own provider and AddCascadingAuthenticationState().
        Services.AddCascadingAuthenticationState();
        Services.AddSingleton<AuthenticationStateProvider>(new HostProvider());
        var state = new AdminAuthenticationState();
        state.Set(AdminContextTests.Admin("a-1", "Ada Admin"));
        Services.AddSingleton(state);

        var routes = Render<AdminRoutes>();

        var dashboard = routes.Find(".adminkit-dashboard");
        Assert.Equal("Ada Admin", dashboard.TextContent.Trim());
        Assert.DoesNotContain("Host user", routes.Markup, StringComparison.Ordinal);
    }

    private sealed class HostProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
                new ClaimsIdentity([new Claim(ClaimTypes.Name, "Host user")], "Host"))));
    }
}
