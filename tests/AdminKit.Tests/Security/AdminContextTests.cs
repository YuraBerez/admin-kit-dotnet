using System.Net;
using System.Security.Claims;
using AdminKit.Hosting;
using AdminKit.Security;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Tests.Security;

public sealed class AdminContextTests
{
    [Fact]
    public void Without_a_request_the_actor_is_anonymous()
    {
        var context = new AdminContext(new AdminAuthenticationState());

        Assert.Same(AdminActor.Anonymous, context.Actor);
        Assert.False(context.IsMfaSession);
        Assert.Null(context.RemoteIp);
        Assert.False(string.IsNullOrEmpty(context.CorrelationId));
    }

    [Fact]
    public void Capture_takes_the_admin_ip_and_correlation_id_of_the_request()
    {
        var state = new AdminAuthenticationState();
        var context = new AdminContext(state);
        var http = Request(Admin("a-1", "Ada"));

        context.Capture(http);

        Assert.Equal(new AdminActor("a-1", "Ada", AdminActorKind.Admin), context.Actor);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), context.RemoteIp);
        Assert.Equal("trace-1", context.CorrelationId);
        Assert.Same(http.User, state.User);
    }

    [Fact]
    public void An_admin_without_a_name_shows_the_id()
    {
        var context = new AdminContext(new AdminAuthenticationState());

        context.Capture(Request(Admin("a-1", name: null)));

        Assert.Equal(new AdminActor("a-1", "a-1", AdminActorKind.Admin), context.Actor);
    }

    [Fact]
    public void A_principal_without_an_admin_id_is_anonymous()
    {
        var context = new AdminContext(new AdminAuthenticationState());

        context.Capture(Request(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "x")], "AdminKit"))));

        Assert.Same(AdminActor.Anonymous, context.Actor);
    }

    [Fact]
    public void An_unauthenticated_principal_is_anonymous()
    {
        var context = new AdminContext(new AdminAuthenticationState());

        context.Capture(Request(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "a-1")]))));

        Assert.Same(AdminActor.Anonymous, context.Actor);
    }

    [Fact]
    public async Task The_state_gives_the_captured_principal()
    {
        var state = new AdminAuthenticationState();
        Assert.False((await state.GetAsync()).User.Identity?.IsAuthenticated);

        var admin = Admin("a-1", "Ada");
        state.Set(admin);

        Assert.Same(admin, (await state.GetAsync()).User);
    }

    [Fact]
    public async Task Circuit_handler_captures_only_an_admin_hub_request()
    {
        var hostRequest = Request(Admin("host", "Host user"));
        var hostContext = new AdminContext(new AdminAuthenticationState());
        await new AdminCircuitHandler(new HttpContextAccessor { HttpContext = hostRequest }, hostContext).OnCircuitOpenedAsync(null!, CancellationToken.None);
        Assert.Same(AdminActor.Anonymous, hostContext.Actor);

        var adminRequest = Request(Admin("a-1", "Ada"));
        AdminKitBranch.MarkAdminRequest(adminRequest);
        var adminContext = new AdminContext(new AdminAuthenticationState());
        await new AdminCircuitHandler(new HttpContextAccessor { HttpContext = adminRequest }, adminContext).OnCircuitOpenedAsync(null!, CancellationToken.None);
        Assert.Equal("a-1", adminContext.Actor.Id);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), adminContext.RemoteIp);
    }

    [Fact]
    public async Task Circuit_handler_without_a_request_changes_nothing()
    {
        var context = new AdminContext(new AdminAuthenticationState());

        await new AdminCircuitHandler(new HttpContextAccessor(), context).OnCircuitOpenedAsync(null!, CancellationToken.None);

        Assert.Same(AdminActor.Anonymous, context.Actor);
    }

    internal static ClaimsPrincipal Admin(string id, string? name)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, id) };
        if (name is not null)
        {
            claims.Add(new Claim(ClaimTypes.Name, name));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme));
    }

    private static DefaultHttpContext Request(ClaimsPrincipal user)
    {
        var http = new DefaultHttpContext { User = user, TraceIdentifier = "trace-1" };
        http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
        return http;
    }
}
