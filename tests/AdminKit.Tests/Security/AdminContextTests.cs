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
        var hostState = new AdminAuthenticationState();
        var hostContext = new AdminContext(hostState);
        await new SessionFixture().Handler(hostRequest, hostState).OnCircuitOpenedAsync(null!, CancellationToken.None);
        Assert.Same(AdminActor.Anonymous, hostContext.Actor);

        var adminRequest = Request(Admin("a-1", "Ada"));
        AdminKitBranch.MarkAdminRequest(adminRequest);
        var adminState = new AdminAuthenticationState();
        var adminContext = new AdminContext(adminState);
        await new SessionFixture().Handler(adminRequest, adminState, context: adminContext).OnCircuitOpenedAsync(null!, CancellationToken.None);
        Assert.Equal("a-1", adminContext.Actor.Id);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), adminContext.RemoteIp);
    }

    [Fact]
    public async Task Circuit_handler_without_a_request_changes_nothing()
    {
        var state = new AdminAuthenticationState();
        var context = new AdminContext(state);

        await new SessionFixture().Handler(null, state).OnCircuitOpenedAsync(null!, CancellationToken.None);

        Assert.Same(AdminActor.Anonymous, context.Actor);
    }

    [Fact]
    public void Mfa_session_only_with_the_amr_value_mfa()
    {
        var fixture = new SessionFixture();
        Assert.True(Context(fixture.Admin(Guid.NewGuid(), mfa: true)).IsMfaSession);
        Assert.False(Context(fixture.Admin(Guid.NewGuid(), mfa: false)).IsMfaSession);
        Assert.False(Context(new ClaimsPrincipal(new ClaimsIdentity())).IsMfaSession);

        // A host principal with an amr claim but not authenticated by any scheme.
        Assert.False(Context(new ClaimsPrincipal(new ClaimsIdentity([new Claim(AdminClaims.Amr, AdminClaims.Mfa)]))).IsMfaSession);
    }

    [Fact]
    public async Task Mfa_session_in_a_circuit_follows_the_hub_request_and_ends_with_the_sign_out()
    {
        var fixture = new SessionFixture();
        var request = Request(fixture.Admin(Guid.NewGuid(), mfa: true));
        AdminKitBranch.MarkAdminRequest(request);
        var state = new AdminAuthenticationState();
        var context = new AdminContext(state);
        using var handler = fixture.Handler(request, state);

        await handler.OnCircuitOpenedAsync(null!, CancellationToken.None);
        Assert.True(context.IsMfaSession);

        state.SignOut();
        Assert.False(context.IsMfaSession);
        Assert.Same(AdminActor.Anonymous, context.Actor);
    }

    [Fact]
    public void Via_is_mcp_only_for_a_token_principal_and_null_for_the_ui()
    {
        Assert.Null(Context(Admin("a-1", "Ada")).Via);
        Assert.Equal("mcp", Context(WithVia(Admin("a-1", "Ada"), "mcp", tokenId: "t-1")).Via);
    }

    [Fact]
    public void Via_without_a_token_id_is_ignored()
    {
        // A claims transformation on a cookie principal can add the claim; the token ID is missing.
        Assert.Null(Context(WithVia(Admin("a-1", "Ada"), "mcp")).Via);
        Assert.Null(Context(WithVia(Admin("a-1", "Ada"), "mcp", tokenId: string.Empty)).Via);
    }

    [Theory]
    [InlineData("")]
    [InlineData("web")]
    [InlineData("MCP")]
    [InlineData("012345678901234567890")]
    public void An_unknown_via_value_is_ignored_also_with_a_token_id(string via) =>
        Assert.Null(Context(WithVia(Admin("a-1", "Ada"), via, tokenId: "t-1")).Via);

    [Fact]
    public void Via_on_another_identity_does_not_count()
    {
        var other = new ClaimsPrincipal(new ClaimsIdentity([new Claim(AdminClaims.Via, "mcp"), new Claim(AdminClaims.TokenId, "t-1")], "Bearer"));
        var both = new ClaimsPrincipal([Admin("a-1", "Ada").Identity as ClaimsIdentity ?? throw new InvalidOperationException(), (ClaimsIdentity)other.Identity!]);
        Assert.Null(Context(both).Via);
    }

    private static ClaimsPrincipal WithVia(ClaimsPrincipal user, string via, string? tokenId = null)
    {
        var identity = (ClaimsIdentity)user.Identity!;
        identity.AddClaim(new Claim(AdminClaims.Via, via));
        if (tokenId is not null)
        {
            identity.AddClaim(new Claim(AdminClaims.TokenId, tokenId));
        }

        return user;
    }

    private static AdminContext Context(ClaimsPrincipal user)
    {
        var context = new AdminContext(new AdminAuthenticationState());
        context.Capture(Request(user));
        return context;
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
