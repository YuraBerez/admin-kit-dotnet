using System.Net;
using System.Security.Claims;
using AdminKit.Accounts;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.IntegrationTests.Roles;
using AdminKit.Security;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>The stored sessions through the real cookie pipeline: a sign-in writes a row, a revoked row ends the cookie.</summary>
public sealed class SessionRegistryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Cookie = "__Secure-AdminKit";

    [Fact]
    public async Task A_sign_in_stores_a_session_with_a_device_text_and_a_shortened_address()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host, "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:130.0) Gecko/20100101 Firefox/130.0");

        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_sessions"));
        Assert.Equal("Firefox on Windows", await host.ScalarAsync<string>("SELECT device FROM admin.admin_sessions"));
        var ip = await host.ScalarAsync<string?>("SELECT ip_summary FROM admin.admin_sessions");
        Assert.True(ip is null || ip.EndsWith(".0", StringComparison.Ordinal) || ip.EndsWith("::", StringComparison.Ordinal), ip);
        using var page = await browser.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Fact]
    public async Task A_revoked_session_is_rejected_on_the_next_request_on_the_same_instance()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);
        using (var warm = await browser.GetAsync("/admin/"))
        {
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        }

        var session = await host.ScalarAsync<Guid>("SELECT id FROM admin.admin_sessions");
        var other = await RoleRows.SuperAdminAsync(host.Database);
        using (var scope = host.Factory.Services.CreateScope())
        {
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, other.ToString()), new Claim(AdminClaims.Amr, AdminClaims.Password), new Claim(AdminClaims.Amr, AdminClaims.Mfa) };
            scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
            await scope.ServiceProvider.GetRequiredService<IAdminSessionService>().RevokeAsync(session);
        }

        using var page = await browser.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith("/admin/login", Browser.Target(page), StringComparison.Ordinal);
        Assert.Null(browser.Cookie(Cookie));
    }

    [Fact]
    public async Task A_revoked_session_is_rejected_with_401_by_the_hub_and_the_keep_alive_and_after_the_cache_time_on_another_instance()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var browser = await SignInAsync(host);
        using (var warm = await browser.GetAsync("/admin/"))
        {
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        }

        // Another instance writes the revoke: this instance's cache still says active, for the cache time.
        await host.ExecuteAsync("UPDATE admin.admin_sessions SET revoked_at = now()");
        using (var within = await browser.GetAsync("/admin/"))
        {
            Assert.Equal(HttpStatusCode.OK, within.StatusCode);
        }

        host.Time.Advance(AdminSessionCache.Lifetime + TimeSpan.FromSeconds(1));
        using var keepAlive = await browser.GetAsync("/admin/_session/keepalive", r => r.Headers.Add(AdminCookieEvents.KeepAliveHeader, "keepalive"));

        Assert.Equal(HttpStatusCode.Unauthorized, keepAlive.StatusCode);
        using var after = await browser.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    [Fact]
    public async Task An_expired_row_and_a_cookie_without_a_stored_row_end_the_session()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var expired = await host.SignInAsync("owner@example.com", secret);
        await host.ExecuteAsync("UPDATE admin.admin_sessions SET expires_at = timestamptz '2000-01-01'");
        host.Time.Advance(AdminSessionCache.Lifetime + TimeSpan.FromSeconds(1));
        using var a = await expired.GetAsync("/admin/");

        host.Time.Advance(TimeSpan.FromSeconds(31));
        using var gone = await host.SignInAsync("owner@example.com", secret);
        await host.ExecuteAsync("DELETE FROM admin.admin_sessions");
        host.Time.Advance(AdminSessionCache.Lifetime + TimeSpan.FromSeconds(1));
        using var b = await gone.GetAsync("/admin/");

        Assert.Equal(HttpStatusCode.Redirect, a.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, b.StatusCode);
    }

    private static async Task<Browser> SignInAsync(SignInHost host, string? userAgent = null)
    {
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        var browser = host.NewBrowser();
        if (userAgent is not null)
        {
            browser.Client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        }

        using var password = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        using var mfa = await browser.SubmitAsync("/admin/login/mfa", ("Code", host.Code(secret)));
        Assert.NotNull(browser.Cookie(Cookie));
        return browser;
    }
}
