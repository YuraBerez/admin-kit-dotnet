using System.Net;
using System.Text.Json;
using AdminKit.Hosting;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Pipeline;

/// <summary>Scenarios <c>plain</c> and <c>fallback</c> (host catch-all and fallback file).</summary>
public sealed class BranchTests
{
    [Fact]
    public async Task Without_a_cookie_the_admin_redirects_to_its_login_page()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/");

        PipelineHost.AssertLoginRedirect(response, "/admin/login", "/admin/");
    }

    [Fact]
    public async Task The_login_page_is_anonymous_with_an_antiforgery_form()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/login");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("name=\"__RequestVerificationToken\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"Password\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_admin_cookie_is_scoped_to_the_prefix_and_strict()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/test/sign-in");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Secure-AdminKit=", cookie, StringComparison.Ordinal);
        var attributes = cookie.Split("; ").Skip(1).ToList();
        Assert.Contains("path=/admin", attributes);
        Assert.Contains("secure", attributes);
        Assert.Contains("samesite=strict", attributes);
        Assert.Contains("httponly", attributes);
    }

    [Fact]
    public async Task Admin_context_has_the_admin_ip_and_correlation_id()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var anonymous = await client.GetAsync("/admin/test/context");
        using var admin = await client.GetAsync("/admin/test/context", host.AdminCookie());

        var a = JsonDocument.Parse(await anonymous.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Anonymous", a.GetProperty("kind").GetString());
        Assert.Equal("anonymous", a.GetProperty("id").GetString());
        Assert.Equal("192.0.2.10", a.GetProperty("remoteIp").GetString());
        Assert.False(string.IsNullOrEmpty(a.GetProperty("correlationId").GetString()));

        var b = JsonDocument.Parse(await admin.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Admin", b.GetProperty("kind").GetString());
        Assert.Equal("admin-1", b.GetProperty("id").GetString());
        Assert.Equal(PipelineHost.AdminName, b.GetProperty("displayName").GetString());
        Assert.NotEqual(a.GetProperty("correlationId").GetString(), b.GetProperty("correlationId").GetString());
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/")]
    public async Task A_host_catch_all_and_fallback_do_not_take_the_admin(string url)
    {
        await using var host = PipelineHost.Create("fallback");
        using var client = host.Client();

        using var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/login", response.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task With_a_cookie_the_shell_renders_under_the_prefix()
    {
        await using var host = PipelineHost.Create("fallback");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/", host.AdminCookie());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<base href=\"/admin/\" />", html, StringComparison.Ordinal);
        Assert.Contains(PipelineHost.AdminName, html, StringComparison.Ordinal);
        Assert.Contains("_framework/blazor.web.js", html, StringComparison.Ordinal);
        Assert.Contains("_content/MudBlazor/MudBlazor.min", html, StringComparison.Ordinal);
        Assert.Contains("_content/AdminKit/adminkit", html, StringComparison.Ordinal);
        Assert.Contains("mud-nav-link", html, StringComparison.Ordinal);
        Assert.Contains("<aside", html, StringComparison.Ordinal);
        Assert.Contains(">Dashboard<", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_admin_path_is_an_admin_404_not_the_host_fallback()
    {
        await using var host = PipelineHost.Create("fallback");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/nope", host.AdminCookie());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("host index", body, StringComparison.Ordinal);
        Assert.DoesNotContain("host catch-all", body, StringComparison.Ordinal);
        Assert.Contains("Page not found", body, StringComparison.Ordinal);
        Assert.Contains("<base href=\"/admin/\" />", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_cookie_an_unknown_admin_path_is_the_static_404_page()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        // Not a redirect: the login page does not exist yet, and a redirect to it would loop.
        using var response = await client.GetAsync("/admin/nope");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Page not found", body, StringComparison.Ordinal);
        Assert.DoesNotContain(PipelineHost.AdminName, body, StringComparison.Ordinal);
        Assert.DoesNotContain("<!--Blazor:", body, StringComparison.Ordinal);
        Assert.DoesNotContain("mud-nav-link", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<aside", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/admin/nope")]
    [InlineData("/admin/not-found")]
    [InlineData("/admin/login")]
    [InlineData("/admin/")]
    [InlineData("/admin/index.html")]
    public async Task No_anonymous_admin_response_names_a_host_file(string url)
    {
        await using var host = PipelineHost.Create("fallback");
        using var client = host.Client();

        // The test host's manifest has _framework/dotnet.host-test.js (a host WebAssembly file).
        using var response = await client.GetAsync(url);

        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("dotnet.host-test", body, StringComparison.Ordinal);
        Assert.DoesNotContain("importmap", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_shell_has_no_import_map_of_the_host_files()
    {
        await using var host = PipelineHost.Create("fallback");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/", host.AdminCookie());

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("dotnet.host-test", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_endpoint_status_keeps_its_own_response()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        // The hub denies the anonymous negotiate; only paths without an endpoint get the not-found page.
        using var response = await client.NegotiateAsync("/admin/_blazor");

        PipelineHost.AssertDenied(response);
        Assert.DoesNotContain("Page not found", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/admin/_framework/blazor.web.js")]
    [InlineData("/admin/_content/MudBlazor/MudBlazor.min.css")]
    [InlineData("/admin/_content/MudBlazor/MudBlazor.min.js")]
    [InlineData("/admin/_content/AdminKit/adminkit.css")]
    public async Task Admin_static_assets_need_no_cookie(string url)
    {
        await using var host = PipelineHost.Create("fallback");
        using var client = host.Client();

        using var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Host_static_files_under_the_prefix_are_not_anonymous()
    {
        await using var host = PipelineHost.Create("fallback");
        using var client = host.Client();

        using var anonymous = await client.GetAsync("/admin/index.html");

        PipelineHost.AssertLoginRedirect(anonymous, "/admin/login", "/admin/index.html");
    }

    [Fact]
    public async Task The_admin_cookie_is_not_a_host_user()
    {
        // The plain host has no scheme of its own, so AdminKit is its implicit default scheme.
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var hostProbe = await client.GetAsync("/test/host-user", host.AdminCookie());
        using var adminProbe = await client.GetAsync("/admin/test/context", host.AdminCookie());

        Assert.Equal(string.Empty, await hostProbe.Content.ReadAsStringAsync());
        Assert.Contains("\"admin-1\"", await adminProbe.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_cookie_path_is_the_configured_prefix_in_any_request_casing()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var response = await client.GetAsync("/ADMIN/test/sign-in");

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("path=/admin", cookie.Split("; "));
    }

    [Fact]
    public async Task Host_routes_outside_the_prefix_do_not_change()
    {
        await using var host = PipelineHost.Create("fallback");
        using var client = host.Client();

        using var response = await client.GetAsync("/other");

        Assert.Equal("host catch-all", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_guard_endpoint_is_anonymous_and_not_in_the_api_description()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        var guard = Assert.Single(
            host.Services.GetRequiredService<EndpointDataSource>().Endpoints,
            e => e.DisplayName == AdminKitBranch.GuardDisplayName);

        Assert.Equal("/admin/{**path}", ((RouteEndpoint)guard).RoutePattern.RawText);
        Assert.NotNull(guard.Metadata.GetMetadata<IAllowAnonymous>());
        Assert.NotNull(guard.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>());
    }
}
