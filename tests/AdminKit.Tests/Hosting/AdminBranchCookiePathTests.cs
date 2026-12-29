using System.Security.Claims;
using AdminKit.Hosting;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Hosting;

/// <summary>U6: the cookie path fails closed for a marked endpoint and for a path below a registered pattern.</summary>
public sealed class AdminBranchCookiePathTests
{
    [Fact]
    public async Task A_marked_endpoint_on_the_cookie_path_gets_401_without_a_capture_or_an_authentication()
    {
        var (context, authentication, state) = Context("/adminkit_mcp", new McpEndpointMarker("Bearer.Test"));
        var next = false;

        await AdminKitBranch.CookiePathAsync(context, _ =>
        {
            next = true;
            return Task.CompletedTask;
        });

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.False(next);
        Assert.Empty(authentication.Schemes);
        Assert.Null(state.User.Identity!.AuthenticationType);
    }

    [Theory]
    [InlineData("/adminkit_mcp")]
    [InlineData("/adminkit_mcp/x")]
    [InlineData("/ADMINKIT_MCP/x/y")]
    public async Task A_path_below_a_registered_pattern_on_an_unmarked_endpoint_gets_401(string path)
    {
        // A host matcher policy made a lower, unmarked route win.
        var (context, authentication, state) = Context(path, marker: null);

        await AdminKitBranch.CookiePathAsync(context, _ => Task.CompletedTask);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Empty(authentication.Schemes);
        Assert.Null(state.User.Identity!.AuthenticationType);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/adminkit_mcpx")]
    [InlineData("/x/adminkit_mcp")]
    [InlineData("/adminkit_other")]
    public async Task Another_path_authenticates_the_cookie_and_captures_it(string path)
    {
        var (context, authentication, state) = Context(path, marker: null);
        var next = false;

        await AdminKitBranch.CookiePathAsync(context, _ =>
        {
            next = true;
            return Task.CompletedTask;
        });

        Assert.True(next);
        Assert.Equal([AdminKitAuthentication.Scheme], authentication.Schemes);
        Assert.Equal(AdminKitAuthentication.Scheme, state.User.Identity!.AuthenticationType);
    }

    private static (DefaultHttpContext Context, RecordingAuthentication Authentication, AdminAuthenticationState State) Context(string path, McpEndpointMarker? marker)
    {
        var authentication = new RecordingAuthentication();
        var state = new AdminAuthenticationState();
        var services = new ServiceCollection()
            .AddSingleton<IAuthenticationService>(authentication)
            .AddSingleton(state)
            .AddSingleton<AdminContext>()
            .AddSingleton(new AdminBranchEndpoint("/adminkit_mcp", "Bearer.Test", "Bearer.Test", _ => { }))
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = path;
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, marker is null ? EndpointMetadataCollection.Empty : new EndpointMetadataCollection(marker), "test"));
        return (context, authentication, state);
    }

    private sealed class RecordingAuthentication : IAuthenticationService
    {
        public List<string?> Schemes { get; } = [];

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
        {
            Schemes.Add(scheme);
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-1")], AdminKitAuthentication.Scheme));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, scheme!)));
        }

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
    }
}
