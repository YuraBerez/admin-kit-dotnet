using System.Net;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Logging;

namespace AdminKit.IntegrationTests.Hardening;

/// <summary><c>RequireHost</c>, <c>AllowNetworks</c> and forwarded headers.</summary>
public sealed class AllowlistTests
{
    private const string Login = "/admin/login";

    [Theory]
    [InlineData("https://admin.example.com", HttpStatusCode.OK)]
    [InlineData("https://ADMIN.example.com", HttpStatusCode.OK)]
    [InlineData("https://app.example.com", HttpStatusCode.NotFound)]
    [InlineData("https://localhost", HttpStatusCode.NotFound)]
    public async Task RequireHost_gives_404_for_another_host(string origin, HttpStatusCode expected)
    {
        await using var host = Host(("AdminKit:RequireHost", "admin.example.com"));
        using var client = host.Client();

        using var page = await client.GetAsync(new Uri(origin + Login));
        using var asset = await client.GetAsync(new Uri(origin + "/admin/_content/AdminKit/adminkit.css"));

        Assert.Equal(expected, page.StatusCode);
        Assert.Equal(expected, asset.StatusCode);
    }

    [Fact]
    public async Task A_refused_request_gets_no_admin_page()
    {
        await using var host = Host(("AdminKit:RequireHost", "admin.example.com"));
        using var client = host.Client();

        using var page = await client.GetAsync(new Uri("https://app.example.com/admin/login"));

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Empty(await page.Content.ReadAsStringAsync());
        Assert.False(page.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task RequireHost_does_not_change_host_endpoints()
    {
        await using var host = Host(("AdminKit:RequireHost", "admin.example.com"));
        using var client = host.Client();

        using var response = await client.GetAsync(new Uri("https://app.example.com/test/host-user"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.NotFound)] // the test remote address 192.0.2.10
    [InlineData("10.1.2.3", HttpStatusCode.OK)]
    [InlineData("::ffff:10.1.2.3", HttpStatusCode.OK)]
    [InlineData("2001:db8::7", HttpStatusCode.OK)]
    [InlineData("203.0.113.5", HttpStatusCode.NotFound)]
    public async Task AllowNetworks_gives_404_outside_the_networks(string? remoteIp, HttpStatusCode expected)
    {
        await using var host = Host(("AdminKit:AllowNetworks", "10.0.0.0/8,2001:db8::/32"));
        using var client = host.Client();

        using var page = await Get(client, Login, remoteIp);

        Assert.Equal(expected, page.StatusCode);
    }

    [Fact]
    public async Task The_hub_is_refused_outside_the_networks_too()
    {
        await using var host = Host(("AdminKit:AllowNetworks", "10.0.0.0/8"));
        using var client = host.Client();

        using var negotiate = await client.NegotiateAsync("/admin/_blazor", host.AdminCookie());

        Assert.Equal(HttpStatusCode.NotFound, negotiate.StatusCode);
    }

    [Theory]
    // Trusted proxy: the forwarded client address is used.
    [InlineData("proxy:192.0.2.10", "10.1.2.3", HttpStatusCode.OK)]
    [InlineData("proxy:192.0.2.10", "203.0.113.5", HttpStatusCode.NotFound)]
    // A proxy that is not trusted: the header is ignored and the connection address (192.0.2.10) is checked.
    [InlineData("proxy:198.51.100.1", "10.1.2.3", HttpStatusCode.NotFound)]
    // Trust all: any client can fake its address (the start warning says so).
    [InlineData("trust-all", "10.1.2.3", HttpStatusCode.OK)]
    public async Task AllowNetworks_with_forwarded_headers(string forwarded, string forwardedFor, HttpStatusCode expected)
    {
        await using var host = Host(("AdminKit:AllowNetworks", "10.0.0.0/8"), ("ForwardedHeaders", forwarded));
        using var client = host.Client();

        using var request = new HttpRequestMessage(HttpMethod.Get, Login);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var page = await client.SendAsync(request);

        Assert.Equal(expected, page.StatusCode);
    }

    [Theory]
    [InlineData("trust-all", "10.0.0.0/8", true)]
    [InlineData("proxy:192.0.2.10", "10.0.0.0/8", false)]
    [InlineData("trust-all", null, false)]
    [InlineData(null, "10.0.0.0/8", false)]
    public async Task A_warning_on_start_when_the_allowlist_trusts_every_forwarded_address(string? forwarded, string? networks, bool warns)
    {
        await using var host = Host(("AdminKit:AllowNetworks", networks), ("ForwardedHeaders", forwarded));
        host.Client().Dispose();

        var warning = host.Log.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("X-Forwarded-For", StringComparison.Ordinal));
        Assert.Equal(warns, warning);
    }

    [Theory]
    [InlineData("AdminKit:RequireHost", "admin.example.com", "https://app.example.com", null, HttpStatusCode.NotFound)]
    [InlineData("AdminKit:AllowNetworks", "10.0.0.0/8", "https://admin.example.com", null, HttpStatusCode.NotFound)]
    [InlineData(null, null, "https://admin.example.com", "same-site", HttpStatusCode.Forbidden)]
    public async Task With_AdminKit_as_the_only_scheme_a_refused_request_gets_no_session_check_and_no_renewal(
        string? key, string? value, string origin, string? fetchSite, HttpStatusCode expected)
    {
        // "plain": the host's implicit authentication validates the admin cookie before the branch.
        // The database of the host is never opened, so a stamp check would throw.
        await using var host = key is null ? Host() : Host((key, value));
        using var client = host.Client();
        var now = DateTimeOffset.UtcNow;
        var cookie = host.AdminCookie(Guid.NewGuid().ToString(), issuedAt: now.AddMinutes(-20), checkedAt: now.AddMinutes(-10));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin + "/admin/"));
        request.Headers.Add("Cookie", cookie);
        if (fetchSite is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", fetchSite);
            request.Headers.Add("Sec-Fetch-Mode", "no-cors");
            request.Headers.Add("Sec-Fetch-Dest", "image");
        }

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"), "The admin cookie was renewed or deleted.");
    }

    [Fact]
    public async Task The_same_cookie_on_an_allowed_request_does_check_the_session()
    {
        // The control of the test above: an allowed request runs the stamp check (the database fails).
        await using var host = Host(("AdminKit:RequireHost", "admin.example.com"));
        using var client = host.Client();
        var now = DateTimeOffset.UtcNow;
        var cookie = host.AdminCookie(Guid.NewGuid().ToString(), issuedAt: now.AddMinutes(-20), checkedAt: now.AddMinutes(-10));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://admin.example.com/admin/"));
        request.Headers.Add("Cookie", cookie);

        await Assert.ThrowsAnyAsync<Exception>(() => client.SendAsync(request));
    }

    private static TestHostFactory Host(params (string Key, string? Value)[] settings) =>
        PipelineHost.Create("plain", extra: settings.ToDictionary(s => s.Key, s => s.Value));

    private static Task<HttpResponseMessage> Get(HttpClient client, string url, string? remoteIp)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (remoteIp is not null)
        {
            request.Headers.Add(TestHost.Program.TestRemoteIpHeader, remoteIp);
        }

        return SendAndDisposeAsync(client, request);
    }

    private static async Task<HttpResponseMessage> SendAndDisposeAsync(HttpClient client, HttpRequestMessage request)
    {
        using (request)
        {
            return await client.SendAsync(request);
        }
    }
}
