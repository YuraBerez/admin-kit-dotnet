using System.Net;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Pipeline;

/// <summary>Hosts with JWT bearer: <c>jwt</c>, <c>jwt-single</c> and <c>jwt-implicit</c>.</summary>
public sealed class JwtHostTests
{
    [Theory]
    [InlineData("jwt")]
    [InlineData("jwt-single")]
    [InlineData("jwt-implicit")]
    public async Task The_host_default_scheme_stays_the_bearer_scheme(string scenario)
    {
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();

        var schemes = host.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        Assert.Equal("Bearer", (await schemes.GetDefaultAuthenticateSchemeAsync())?.Name);
        Assert.Equal("Bearer", (await schemes.GetDefaultChallengeSchemeAsync())?.Name);
    }

    [Theory]
    [InlineData("jwt")]
    [InlineData("jwt-single")]
    [InlineData("jwt-implicit")]
    public async Task The_host_api_still_authenticates_with_a_jwt(string scenario)
    {
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();

        using var withJwt = await client.GetAsync("/api/me", jwt: PipelineHost.Jwt());
        using var without = await client.GetAsync("/api/me");
        using var withAdminCookie = await client.GetAsync("/api/me", host.AdminCookie());

        Assert.Equal(HttpStatusCode.OK, withJwt.StatusCode);
        Assert.Equal("\"api-user\"", await withJwt.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, without.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, withAdminCookie.StatusCode);
    }

    [Theory]
    [InlineData("jwt")]
    [InlineData("jwt-single")]
    [InlineData("jwt-implicit")]
    public async Task A_jwt_gives_no_admin_access(string scenario)
    {
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();
        var jwt = PipelineHost.Jwt();

        using var page = await client.GetAsync("/admin/", jwt: jwt);
        using var hub = await client.NegotiateAsync("/admin/_blazor", jwt: jwt);

        PipelineHost.AssertLoginRedirect(page, "/admin/login", "/admin/");
        PipelineHost.AssertDenied(hub);
    }

    [Theory]
    [InlineData("jwt")]
    [InlineData("jwt-implicit")]
    public async Task With_a_host_fallback_policy_the_admin_still_works(string scenario)
    {
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();

        using var asset = await client.GetAsync("/admin/_framework/blazor.web.js");
        using var page = await client.GetAsync("/admin/");
        using var shell = await client.GetAsync("/admin/", host.AdminCookie());
        using var hub = await client.NegotiateAsync("/admin/_blazor", host.AdminCookie());

        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        PipelineHost.AssertLoginRedirect(page, "/admin/login", "/admin/");
        Assert.Equal(HttpStatusCode.OK, shell.StatusCode);
        Assert.Contains(PipelineHost.AdminName, await shell.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, hub.StatusCode);
    }

    [Theory]
    [InlineData("jwt")]
    [InlineData("jwt-implicit")]
    public async Task Host_static_files_under_the_prefix_need_the_admin_cookie(string scenario)
    {
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();

        using var anonymous = await client.GetAsync("/admin/index.html");
        using var withJwt = await client.GetAsync("/admin/index.html", jwt: PipelineHost.Jwt());

        PipelineHost.AssertLoginRedirect(anonymous, "/admin/login", "/admin/index.html");
        PipelineHost.AssertLoginRedirect(withJwt, "/admin/login", "/admin/index.html");
    }

    [Theory]
    [InlineData("jwt")]
    [InlineData("jwt-implicit")]
    public async Task Host_framework_files_under_the_prefix_need_the_admin_cookie(string scenario)
    {
        // wwwroot/_framework/dotnet.host-test.js stands for a host WebAssembly client file.
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();

        using var anonymous = await client.GetAsync("/admin/_framework/dotnet.host-test.js");
        using var withJwt = await client.GetAsync("/admin/_framework/dotnet.host-test.js", jwt: PipelineHost.Jwt());
        using var admin = await client.GetAsync("/admin/_framework/dotnet.host-test.js", host.AdminCookie());
        using var blazorScript = await client.GetAsync("/admin/_framework/blazor.web.js");

        PipelineHost.AssertLoginRedirect(anonymous, "/admin/login", "/admin/_framework/dotnet.host-test.js");
        PipelineHost.AssertLoginRedirect(withJwt, "/admin/login", "/admin/_framework/dotnet.host-test.js");
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, blazorScript.StatusCode);
    }

    [Fact]
    public async Task The_guard_does_not_open_host_routes()
    {
        await using var host = PipelineHost.Create("jwt-implicit");
        using var client = host.Client();

        using var other = await client.GetAsync("/other");
        using var otherWithJwt = await client.GetAsync("/other", jwt: PipelineHost.Jwt());

        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
        Assert.Equal("host catch-all", await otherWithJwt.Content.ReadAsStringAsync());
    }
}
