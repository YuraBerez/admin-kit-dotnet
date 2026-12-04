using System.Net;
using System.Text.RegularExpressions;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.Hardening;

/// <summary>The security headers and the CSP nonce of the admin branch.</summary>
public sealed partial class SecurityHeaderTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Hsts = "max-age=31536000";

    [Fact]
    public async Task The_login_page_gets_every_header_and_every_script_has_the_nonce()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var page = await client.GetAsync(new Uri("https://admin.example.com/admin/login"));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        AssertHtmlHeaders(page);
        Assert.Equal(Hsts, Single(page, "Strict-Transport-Security"));
        AssertScriptsHaveTheNonce(await page.Content.ReadAsStringAsync(), Nonce(page));
    }

    [Fact]
    public async Task Each_response_gets_a_new_nonce()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var first = await client.GetAsync(new Uri("https://admin.example.com/admin/login"));
        using var second = await client.GetAsync(new Uri("https://admin.example.com/admin/login"));

        Assert.NotEqual(Nonce(first), Nonce(second));
    }

    [Fact]
    public async Task The_not_found_page_keeps_the_nonce_of_its_headers()
    {
        // The 404 page is rendered again in a new scope; the nonce must stay the one of the header.
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var page = await client.GetAsync(new Uri("https://admin.example.com/admin/no-such-page"));

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        AssertHtmlHeaders(page);
        AssertScriptsHaveTheNonce(await page.Content.ReadAsStringAsync(), Nonce(page));
    }

    [Fact]
    public async Task A_signed_in_interactive_page_has_the_nonce_on_every_script()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var adminId = await host.CreateAdminAsync();
        using var browser = await host.SignInAsync("owner@example.com", await host.EnableTotpAsync(adminId));

        using var page = await browser.GetAsync("https://admin.example.com/admin/");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        AssertHtmlHeaders(page);
        AssertScriptsHaveTheNonce(await page.Content.ReadAsStringAsync(), Nonce(page));
    }

    [Fact]
    public async Task A_static_file_gets_the_general_headers_but_no_page_policy()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var file = await client.GetAsync(new Uri("https://admin.example.com/admin/_content/AdminKit/adminkit.css"));

        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("nosniff", Single(file, "X-Content-Type-Options"));
        Assert.Equal("no-referrer", Single(file, "Referrer-Policy"));
        Assert.Equal(Hsts, Single(file, "Strict-Transport-Security"));
        Assert.False(file.Headers.Contains("Content-Security-Policy"));
    }

    [Theory]
    [InlineData("https://localhost/admin/login")]
    [InlineData("https://127.0.0.1/admin/login")]
    [InlineData("http://admin.example.com/admin/login")]
    public async Task No_hsts_on_http_or_on_the_local_machine(string url)
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var page = await client.GetAsync(new Uri(url));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.False(page.Headers.Contains("Strict-Transport-Security"));
        Assert.True(page.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task A_host_hsts_header_is_kept()
    {
        await using var host = PipelineHost.Create("plain", extra: new Dictionary<string, string?> { ["HostHsts"] = "true" });
        using var client = host.Client();

        using var page = await client.GetAsync(new Uri("https://admin.example.com/admin/login"));

        // UseHsts with its defaults: 30 days. One header, the host's.
        Assert.Equal("max-age=2592000", Single(page, "Strict-Transport-Security"));
    }

    [Fact]
    public async Task A_host_header_middleware_that_writes_later_cannot_replace_the_admin_headers()
    {
        // The host callback is registered first, so it runs after the admin callback.
        await using var host = PipelineHost.Create("plain", extra: new Dictionary<string, string?> { ["HostHeaders"] = "true" });
        using var client = host.Client();

        using var page = await client.GetAsync(new Uri("https://admin.example.com/admin/login"));
        using var notFound = await client.GetAsync(new Uri("https://admin.example.com/admin/no-such-page"));
        using var hostEndpoint = await client.GetAsync(new Uri("https://admin.example.com/test/host-user"));

        foreach (var response in new[] { page, notFound })
        {
            Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var policies));
            Assert.Equal(["default-src *"], policies.Where(p => p == "default-src *"));
            Assert.Single(policies, p => p.Contains("'nonce-", StringComparison.Ordinal) && p.Contains("frame-ancestors 'none'", StringComparison.Ordinal));
            Assert.Equal("DENY", Single(response, "X-Frame-Options"));
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            Assert.Equal("set", Single(response, "X-Host-Header"));
            AssertScriptsHaveTheNonce(await response.Content.ReadAsStringAsync(), Nonce(response));
        }

        // Outside the admin the host headers are as the host set them.
        Assert.Equal("default-src *", Single(hostEndpoint, "Content-Security-Policy"));
        Assert.Equal("SAMEORIGIN", Single(hostEndpoint, "X-Frame-Options"));
    }

    [Fact]
    public async Task Hsts_can_be_turned_off()
    {
        await using var host = PipelineHost.Create("plain", extra: new Dictionary<string, string?> { ["AdminKit:Options:Hsts"] = "false" });
        using var client = host.Client();

        using var page = await client.GetAsync(new Uri("https://admin.example.com/admin/login"));

        Assert.False(page.Headers.Contains("Strict-Transport-Security"));
        Assert.True(page.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task Host_endpoints_get_no_admin_headers()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var response = await client.GetAsync(new Uri("https://admin.example.com/test/host-user"));

        Assert.False(response.Headers.Contains("Content-Security-Policy"));
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    internal static string Nonce(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var policies));
        var policy = policies.Single(p => p.Contains("'nonce-", StringComparison.Ordinal));
        var match = NoncePattern().Match(policy);
        Assert.True(match.Success, policy);
        return match.Groups[1].Value;
    }

    internal static void AssertScriptsHaveTheNonce(string html, string nonce)
    {
        var scripts = ScriptTag().Matches(html).Select(m => m.Value).ToList();
        Assert.NotEmpty(scripts);
        // The browser decodes the attribute (Razor writes + as &#x2B;).
        Assert.All(scripts, tag => Assert.Equal(nonce, WebUtility.HtmlDecode(NonceAttribute().Match(tag).Groups[1].Value)));
    }

    private static void AssertHtmlHeaders(HttpResponseMessage page)
    {
        var policy = Single(page, "Content-Security-Policy");
        Assert.Contains("script-src 'nonce-", policy, StringComparison.Ordinal);
        Assert.Contains("'strict-dynamic' 'self';", policy, StringComparison.Ordinal);
        Assert.Contains("style-src 'self' 'unsafe-inline'", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.Equal("nosniff", Single(page, "X-Content-Type-Options"));
        Assert.Equal("no-referrer", Single(page, "Referrer-Policy"));
        Assert.Equal("DENY", Single(page, "X-Frame-Options"));
        Assert.Equal("camera=(), microphone=(), geolocation=()", Single(page, "Permissions-Policy"));
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
    }

    private static string Single(HttpResponseMessage response, string name)
    {
        Assert.True(response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values), $"No {name} header.");
        return Assert.Single(values!);
    }

    [GeneratedRegex("'nonce-([A-Za-z0-9+/=]+)'")]
    private static partial Regex NoncePattern();

    [GeneratedRegex("\\snonce=\"([^\"]*)\"")]
    private static partial Regex NonceAttribute();

    [GeneratedRegex("<script\\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptTag();
}
