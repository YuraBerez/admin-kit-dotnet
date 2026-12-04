using System.Net;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.Hardening;

/// <summary>
/// <c>Sec-Fetch-*</c> rules: a page of another origin (also a same-site one, which gets the
/// <c>SameSite=Strict</c> cookie) cannot use or extend an admin session in the background.
/// </summary>
public sealed class FetchMetadataTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Cookie = "__Secure-AdminKit";

    [Theory]
    [InlineData("GET", null, null, null, HttpStatusCode.OK)]
    [InlineData("GET", "same-origin", "cors", "empty", HttpStatusCode.OK)]
    [InlineData("GET", "none", "navigate", "document", HttpStatusCode.OK)]
    [InlineData("GET", "same-site", "navigate", "document", HttpStatusCode.OK)]
    [InlineData("GET", "cross-site", "navigate", "document", HttpStatusCode.OK)]
    [InlineData("GET", "same-site", "no-cors", "image", HttpStatusCode.Forbidden)]
    [InlineData("GET", "same-site", "cors", "empty", HttpStatusCode.Forbidden)]
    [InlineData("GET", "cross-site", "no-cors", "script", HttpStatusCode.Forbidden)]
    [InlineData("GET", "same-site", "navigate", "iframe", HttpStatusCode.Forbidden)]
    [InlineData("POST", "same-site", "navigate", "document", HttpStatusCode.Forbidden)]
    public async Task Admin_request_matrix(string method, string? site, string? mode, string? dest, HttpStatusCode expected)
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);

        using var response = method == "GET"
            ? await browser.GetAsync("/admin/", r => Fetch(r, site, mode, dest))
            : await browser.PostAsync("/admin/logout", [], r => Fetch(r, site, mode, dest));

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task A_refused_request_has_no_body_and_does_not_sign_out()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);

        using (var logout = await browser.PostAsync("/admin/logout", [], r => Fetch(r, "same-site", "navigate", "document")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, logout.StatusCode);
            Assert.Empty(await logout.Content.ReadAsStringAsync());
        }

        using var page = await browser.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Theory]
    [InlineData("same-site", "no-cors", "image")]
    [InlineData("same-site", "navigate", "document")]
    [InlineData("cross-site", "navigate", "document")]
    [InlineData("same-site", "navigate", "iframe")]
    public async Task A_request_of_another_origin_never_renews_the_cookie(string site, string mode, string dest)
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);
        var before = browser.Cookie(Cookie);

        // Past half of the 30-minute idle limit, and past the stamp check interval: a renewal is due.
        host.Time.Advance(TimeSpan.FromMinutes(20));
        using var response = await browser.GetAsync("/admin/", r => Fetch(r, site, mode, dest));

        Assert.False(response.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(Cookie + "=", StringComparison.Ordinal)), "The admin cookie was renewed.");
        Assert.Equal(before, browser.Cookie(Cookie));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("same-origin", "navigate", "document")]
    [InlineData("none", "navigate", "document")]
    public async Task A_request_of_the_admin_or_of_the_user_renews_the_cookie(string? site, string? mode, string? dest)
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);
        var before = browser.Cookie(Cookie);

        host.Time.Advance(TimeSpan.FromMinutes(20));
        using var response = await browser.GetAsync("/admin/", r => Fetch(r, site, mode, dest));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual(before, browser.Cookie(Cookie));
    }

    [Fact]
    public async Task A_same_site_page_cannot_keep_an_unused_session_alive()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);

        // A page on app.example.com loads an image from the admin every 5 minutes; a navigation
        // from it every 10 minutes. Neither extends the session.
        for (var minutes = 5; minutes <= 25; minutes += 5)
        {
            host.Time.Advance(TimeSpan.FromMinutes(5));
            using var image = await browser.GetAsync("/admin/", r => Fetch(r, "same-site", "no-cors", "image"));
            if (minutes % 10 == 0)
            {
                using var link = await browser.GetAsync("/admin/", r => Fetch(r, "same-site", "navigate", "document"));
                Assert.Equal(HttpStatusCode.OK, link.StatusCode);
            }
        }

        host.Time.Advance(TimeSpan.FromMinutes(6));
        using var page = await browser.GetAsync("/admin/", r => Fetch(r, "same-origin", "navigate", "document"));

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith("/admin/login", Browser.Target(page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_keep_alive_of_another_origin_is_refused_before_the_session()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);
        var before = browser.Cookie(Cookie);

        using var response = await browser.GetAsync("/admin/_session/keepalive", r =>
        {
            r.Headers.Add("X-AdminKit-Session", "keepalive");
            Fetch(r, "same-site", "cors", "empty");
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, browser.Cookie(Cookie));
    }

    private static async Task<Browser> SignInAsync(SignInHost host)
    {
        var adminId = await host.CreateAdminAsync();
        return await host.SignInAsync("owner@example.com", await host.EnableTotpAsync(adminId));
    }

    private static void Fetch(HttpRequestMessage request, string? site, string? mode, string? dest)
    {
        if (site is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", site);
        }

        if (mode is not null)
        {
            request.Headers.Add("Sec-Fetch-Mode", mode);
        }

        if (dest is not null)
        {
            request.Headers.Add("Sec-Fetch-Dest", dest);
        }
    }
}
