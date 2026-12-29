using System.Net;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>The session of the admin cookie: lifetimes, revocation, keep-alive and fixation.</summary>
public sealed class SessionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Cookie = "__Secure-AdminKit";

    [Fact]
    public async Task An_unused_session_ends_after_the_idle_limit()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);

        host.Time.Advance(TimeSpan.FromMinutes(31));
        using var page = await browser.GetAsync("/admin/");

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith("/admin/login", Browser.Target(page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Requests_slide_the_idle_limit_but_not_the_absolute_limit()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);

        for (var minutes = 20; minutes < 8 * 60; minutes += 20)
        {
            host.Time.Advance(TimeSpan.FromMinutes(20));
            using var page = await browser.GetAsync("/admin/");
            Assert.True(page.StatusCode == HttpStatusCode.OK, $"Signed out after {minutes} minutes.");
        }

        host.Time.Advance(TimeSpan.FromMinutes(21));
        using var end = await browser.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, end.StatusCode);
    }

    [Fact]
    public async Task The_keep_alive_renews_the_cookie_also_with_a_long_stamp_interval_and_stops_at_the_absolute_limit()
    {
        await using var host = await SignInHost.CreateAsync(postgres, new Dictionary<string, string>
        {
            ["Session:IdleTimeout"] = "00:05:00",
            ["Session:SecurityStampValidationInterval"] = "00:30:00",
        });
        using var browser = await SignInAsync(host);

        for (var i = 0; i < 12; i++)
        {
            host.Time.Advance(TimeSpan.FromSeconds(100));
            var before = browser.Cookie(Cookie);
            using var keepAlive = await KeepAliveAsync(browser);
            Assert.Equal(HttpStatusCode.NoContent, keepAlive.StatusCode);
            Assert.NotEqual(before, browser.Cookie(Cookie));
        }

        using (var page = await browser.GetAsync("/admin/"))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }

        HttpStatusCode last;
        var elapsed = TimeSpan.FromSeconds(1200);
        do
        {
            host.Time.Advance(TimeSpan.FromMinutes(4));
            elapsed += TimeSpan.FromMinutes(4);
            using var keepAlive = await KeepAliveAsync(browser);
            last = keepAlive.StatusCode;
            Assert.False(keepAlive.Headers.Location is not null, "The keep-alive never redirects.");
        }
        while (last == HttpStatusCode.NoContent && elapsed < TimeSpan.FromHours(9));

        Assert.Equal(HttpStatusCode.Unauthorized, last);
        Assert.InRange(elapsed, TimeSpan.FromHours(8), TimeSpan.FromHours(8) + TimeSpan.FromMinutes(4));
    }

    [Theory]
    [InlineData("UPDATE admin.admins SET security_stamp = 'renewed'")]
    [InlineData("UPDATE admin.admins SET is_active = false")]
    [InlineData("DELETE FROM admin.admins")]
    public async Task A_stamp_change_deactivation_or_delete_ends_the_session_after_the_interval(string change)
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);

        await host.ExecuteAsync(change);
        using var within = await browser.GetAsync("/admin/");
        host.Time.Advance(TimeSpan.FromSeconds(61));
        using var after = await browser.GetAsync("/admin/");

        // Deleting the admin deletes its session rows (cascade), so that session ends at once.
        Assert.Equal(change.StartsWith("DELETE", StringComparison.Ordinal) ? HttpStatusCode.Redirect : HttpStatusCode.OK, within.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.Null(browser.Cookie(Cookie));
    }

    [Fact]
    public async Task Sign_in_issues_a_new_cookie_value_and_a_planted_value_is_refused()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = host.NewBrowser();
        const string Planted = "CfDJ8planted-value";
        browser.Cookies[Cookie] = Planted;

        using var password = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        using var mfa = await browser.SubmitAsync("/admin/login/mfa", ("Code", host.Code(secret)));

        Assert.NotEqual(Planted, browser.Cookie(Cookie));
        using var planted = host.NewBrowser();
        planted.Cookies[Cookie] = Planted;
        using var page = await planted.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
    }

    [Fact]
    public async Task The_cookie_is_a_browser_session_cookie()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = host.NewBrowser();
        using var password = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        using var page = await browser.GetAsync("/admin/login/mfa");
        var form = Browser.HiddenFields(await page.Content.ReadAsStringAsync());
        form["Code"] = host.Code(secret);

        using var mfa = await browser.PostAsync("/admin/login/mfa", form);
        var header = mfa.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith(Cookie + "=", StringComparison.Ordinal));

        Assert.DoesNotContain("expires=", header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age=", header, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mfa_required_rejects_a_cookie_with_amr_pwd_only()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var mfa = await client.GetAsync("/admin/", host.AdminCookie(mfa: true));
        using var passwordOnly = await client.GetAsync("/admin/", host.AdminCookie(mfa: false));

        Assert.Equal(HttpStatusCode.OK, mfa.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, passwordOnly.StatusCode);
    }

    [Theory]
    [InlineData("POST", "/admin/_blazor/negotiate?negotiateVersion=1")]
    [InlineData("GET", "/admin/_session/keepalive")]
    [InlineData("POST", "/admin/")]
    public async Task The_hub_the_keep_alive_and_a_post_get_401_without_a_redirect(string method, string url)
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var response = await client.SendAsync(new HttpMethod(method), url, origin: PipelineHost.OwnOrigin);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task A_page_get_without_a_cookie_still_redirects_to_login()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/");

        PipelineHost.AssertLoginRedirect(response, "/admin/login", "/admin/");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("keepalive", "same-site")]
    [InlineData("keepalive", "cross-site")]
    [InlineData("other", null)]
    public async Task A_keep_alive_without_the_header_or_from_another_origin_does_not_renew(string? header, string? fetchSite)
    {
        await using var host = await SignInHost.CreateAsync(postgres, new Dictionary<string, string>
        {
            ["Session:SecurityStampValidationInterval"] = "00:30:00",
        });
        using var browser = await SignInAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(100));

        using var keepAlive = await browser.GetAsync("/admin/_session/keepalive", r =>
        {
            if (header is not null)
            {
                r.Headers.Add(AdminKit.Security.AdminCookieEvents.KeepAliveHeader, header);
            }

            if (fetchSite is not null)
            {
                r.Headers.Add("Sec-Fetch-Site", fetchSite);
            }
        });

        // Another origin is refused by the Sec-Fetch-Site check of the branch (403) before the endpoint (400).
        Assert.Equal(fetchSite is null ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden, keepAlive.StatusCode);
        Assert.False(keepAlive.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(Cookie + "=", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://app.example.com")]
    public async Task A_hub_403_with_a_renewed_admin_cookie_keeps_the_admin_cookie_path(string? origin)
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);

        // The stamp check is due: the host's implicit authentication renews the cookie before the branch.
        host.Time.Advance(TimeSpan.FromSeconds(61));
        using var negotiate = await browser.PostAsync("/admin/_blazor/negotiate?negotiateVersion=1", [], r =>
        {
            if (origin is not null)
            {
                r.Headers.Add("Origin", origin);
            }
        });

        Assert.Equal(HttpStatusCode.Forbidden, negotiate.StatusCode);
        AssertAdminCookiePath(negotiate);
    }

    /// <summary>Every admin cookie of the response (a renewal or a delete) has the admin path, never the host's.</summary>
    internal static void AssertAdminCookiePath(HttpResponseMessage response)
    {
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Where(c => c.StartsWith(Cookie + "=", StringComparison.Ordinal)).ToList()
            : [];
        Assert.NotEmpty(cookies);
        Assert.All(cookies, c => Assert.Contains("path=/admin;", c + ";", StringComparison.OrdinalIgnoreCase));
    }

    private static Task<HttpResponseMessage> KeepAliveAsync(Browser browser) =>
        browser.GetAsync("/admin/_session/keepalive", r => r.Headers.Add(AdminKit.Security.AdminCookieEvents.KeepAliveHeader, "keepalive"));

    private static async Task<Browser> SignInAsync(SignInHost host)
    {
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        return await host.SignInAsync("owner@example.com", secret);
    }
}
