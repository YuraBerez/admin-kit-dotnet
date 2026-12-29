using AdminKit.Hosting;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace AdminKit.Tests.Hosting;

/// <summary>U3: the start checks of a branch endpoint registration. U7: the route rule.</summary>
public sealed class AdminBranchEndpointTests
{
    private const string Scheme = "Bearer.Test";
    private const string Policy = "Bearer.Policy";

    [Fact]
    public void A_valid_registration_and_no_registration_pass()
    {
        Assert.Empty(Validate([Registration()]));
        Assert.Empty(AdminBranchEndpoint.Validate([], Authentication(o => o.DefaultScheme = AdminKitAuthentication.Scheme), new AuthorizationOptions()));
    }

    [Theory]
    [InlineData("/mcp")]
    [InlineData("adminkit_mcp")]
    [InlineData("/adminkit_")]
    [InlineData("/adminkit")]
    [InlineData("/adminkit_mcp/x")]
    [InlineData("/adminkit_mcp/")]
    [InlineData("/adminkit_MCP")]
    [InlineData("/adminkit_{id}")]
    public void A_pattern_outside_the_reserved_prefix_or_with_more_than_one_segment_fails(string pattern)
    {
        var error = Assert.Single(Validate([Registration(pattern: pattern)]));

        Assert.Contains("one literal segment in the reserved prefix", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_duplicate_pattern_or_scheme_fails()
    {
        var authentication = Authentication(o => o.AddScheme("Other", b => b.HandlerType = typeof(CookieAuthenticationHandler)));
        var authorization = Authorization();
        authorization.AddPolicy("Other", p => p.AddAuthenticationSchemes("Other").RequireAuthenticatedUser());

        var patterns = AdminBranchEndpoint.Validate([Registration(), Registration(pattern: "/ADMINKIT_MCP", scheme: "Other", policy: "Other")], authentication, authorization);
        var schemes = AdminBranchEndpoint.Validate([Registration(), Registration(pattern: "/adminkit_other")], authentication, authorization);

        Assert.Contains(patterns, e => e.Contains("is registered more than once", StringComparison.Ordinal));
        Assert.Contains(schemes, e => e.Contains($"the scheme '{Scheme}' is used by more than one registration", StringComparison.Ordinal));
    }

    [Fact]
    public void The_cookie_scheme_or_an_unknown_scheme_fails()
    {
        var authorization = Authorization();
        authorization.AddPolicy("Cookie", p => p.AddAuthenticationSchemes(AdminKitAuthentication.Scheme).RequireAuthenticatedUser());
        authorization.AddPolicy("Unknown", p => p.AddAuthenticationSchemes("Unknown").RequireAuthenticatedUser());

        var cookie = AdminBranchEndpoint.Validate([Registration(scheme: AdminKitAuthentication.Scheme, policy: "Cookie")], Authentication(), authorization);
        var unknown = AdminBranchEndpoint.Validate([Registration(scheme: "Unknown", policy: "Unknown")], Authentication(), authorization);

        Assert.Contains(cookie, e => e.Contains("cannot be the admin cookie scheme", StringComparison.Ordinal));
        Assert.Contains(unknown, e => e.Contains("the scheme 'Unknown' is not registered", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(nameof(AuthenticationOptions.DefaultScheme))]
    [InlineData(nameof(AuthenticationOptions.DefaultAuthenticateScheme))]
    [InlineData(nameof(AuthenticationOptions.DefaultChallengeScheme))]
    [InlineData(nameof(AuthenticationOptions.DefaultForbidScheme))]
    [InlineData(nameof(AuthenticationOptions.DefaultSignInScheme))]
    [InlineData(nameof(AuthenticationOptions.DefaultSignOutScheme))]
    public void The_branch_scheme_as_a_default_scheme_fails(string property)
    {
        var authentication = Authentication(o => typeof(AuthenticationOptions).GetProperty(property)!.SetValue(o, Scheme));

        var error = Assert.Single(AdminBranchEndpoint.Validate([Registration()], authentication, Authorization()));

        Assert.Contains($"is AuthenticationOptions.{property}", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(AuthenticationOptions.DefaultScheme))]
    [InlineData(nameof(AuthenticationOptions.DefaultAuthenticateScheme))]
    public void An_explicit_admin_default_scheme_fails_with_a_registration(string property)
    {
        var authentication = Authentication(o => typeof(AuthenticationOptions).GetProperty(property)!.SetValue(o, AdminKitAuthentication.Scheme));

        var error = Assert.Single(AdminBranchEndpoint.Validate([Registration()], authentication, Authorization()));

        Assert.Contains($"AuthenticationOptions.{property} is 'AdminKit'", error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_admin_challenge_default_is_allowed()
    {
        Assert.Empty(AdminBranchEndpoint.Validate([Registration()], Authentication(o => o.DefaultChallengeScheme = AdminKitAuthentication.Scheme), Authorization()));
    }

    [Fact]
    public void A_missing_policy_or_a_policy_with_other_schemes_or_without_an_authenticated_user_fails()
    {
        var authentication = Authentication(o => o.AddScheme("Other", b => b.HandlerType = typeof(CookieAuthenticationHandler)));
        var authorization = new AuthorizationOptions();
        authorization.AddPolicy("other", p => p.AddAuthenticationSchemes("Other").RequireAuthenticatedUser());
        authorization.AddPolicy("two", p => p.AddAuthenticationSchemes(Scheme, "Other").RequireAuthenticatedUser());
        authorization.AddPolicy("anonymous", p => p.AddAuthenticationSchemes(Scheme).RequireAssertion(_ => true));

        Assert.Contains("is not registered", Assert.Single(AdminBranchEndpoint.Validate([Registration(policy: "missing")], authentication, authorization)), StringComparison.Ordinal);
        foreach (var policy in new[] { "other", "two", "anonymous" })
        {
            var error = Assert.Single(AdminBranchEndpoint.Validate([Registration(policy: policy)], authentication, authorization));
            Assert.Contains("must name only the scheme", error, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("/{slug}/{**rest}", 0)]
    [InlineData("/{slug:alpha}/{**rest}", 0)]
    [InlineData("/{**rest}", 0)]
    [InlineData("/{a}_{b}/x", 0)]
    [InlineData("/_content/AdminKit/x.css", 0)]
    [InlineData("/admins/{Id:guid}", 0)]
    [InlineData("/other/x", -1)]
    [InlineData("/", -1)]
    public void A_route_that_loses_on_precedence_is_allowed(string pattern, int order)
    {
        Assert.False(AdminBranchRoutes.CanShadow(Route(pattern, order), Registration()));
    }

    [Theory]
    [InlineData("/adminkit_mcp/x", 0)]
    [InlineData("/ADMINKIT_MCP", 0)]
    [InlineData("/adminkit_mcp/{id}", 0)]
    [InlineData("/adminkit_mcp/{id}", 5)]
    [InlineData("/{**rest}", -1)]
    [InlineData("/{a}_{b}/x", -1)]
    [InlineData("/{slug}/x", -1)]
    public void A_route_that_can_win_below_the_pattern_is_refused(string pattern, int order)
    {
        Assert.True(AdminBranchRoutes.CanShadow(Route(pattern, order), Registration()));
    }

    [Fact]
    public void The_route_check_skips_marked_routes_and_names_the_shadowing_route()
    {
        var marked = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/adminkit_mcp/{**rest}"), 0, new EndpointMetadataCollection(new McpEndpointMarker(Scheme)), "catch-all");
        var source = new DefaultEndpointDataSource(marked, Route("/adminkit_mcp/x", 0), Route("/{slug}/{**rest}", 0));

        var error = Assert.Single(AdminBranchRoutes.Check([source], [Registration()]));
        Assert.Contains("'/adminkit_mcp/x' (route /adminkit_mcp/x)", error, StringComparison.Ordinal);
        Assert.Empty(AdminBranchRoutes.Check([source], []));
    }

    private static RouteEndpoint Route(string pattern, int order) =>
        new(_ => Task.CompletedTask, RoutePatternFactory.Parse(pattern), order, EndpointMetadataCollection.Empty, "route " + pattern);

    private static AdminBranchEndpoint Registration(string pattern = "/adminkit_mcp", string scheme = Scheme, string policy = Policy) =>
        new(pattern, scheme, policy, _ => { });

    private static IReadOnlyList<string> Validate(IReadOnlyList<AdminBranchEndpoint> registrations) =>
        AdminBranchEndpoint.Validate(registrations, Authentication(), Authorization());

    private static AuthenticationOptions Authentication(Action<AuthenticationOptions>? configure = null)
    {
        var options = new AuthenticationOptions();
        options.AddScheme(AdminKitAuthentication.Scheme, b => b.HandlerType = typeof(CookieAuthenticationHandler));
        options.AddScheme(Scheme, b => b.HandlerType = typeof(CookieAuthenticationHandler));
        configure?.Invoke(options);
        return options;
    }

    private static AuthorizationOptions Authorization()
    {
        var options = new AuthorizationOptions();
        options.AddPolicy(Policy, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());
        return options;
    }
}
