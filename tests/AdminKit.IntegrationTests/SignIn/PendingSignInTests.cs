using System.Net;
using AdminKit.Auth;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>The pending cookie between the password step and the MFA step, and its single-use nonce.</summary>
public sealed class PendingSignInTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Again = "/admin/login?signin=again";
    private const string Pending = AdminSignInService.PendingCookieName;

    [Fact]
    public async Task A_tampered_pending_cookie_goes_back_to_login_and_is_deleted()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = await PasswordStepAsync(host);
        var value = browser.Cookies[Pending];
        browser.Cookies[Pending] = value[..^4] + (value[^4] == 'A' ? "B" : "A") + value[^3..];

        using var page = await browser.GetAsync("/admin/login/mfa");

        Assert.Equal(Again, Browser.Target(page));
        Assert.Null(browser.Cookie(Pending));
    }

    [Fact]
    public async Task A_pending_cookie_expires_after_ten_minutes()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = await PasswordStepAsync(host);

        host.Time.Advance(TimeSpan.FromMinutes(9));
        using var valid = await browser.GetAsync("/admin/login/mfa");
        host.Time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        using var expired = await browser.GetAsync("/admin/login/mfa");

        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.Equal(Again, Browser.Target(expired));
    }

    [Fact]
    public async Task A_pending_cookie_from_before_a_stamp_change_is_refused()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        await host.EnableTotpAsync(id);
        using var browser = await PasswordStepAsync(host);

        await host.ExecuteAsync($"UPDATE admin.admins SET security_stamp = 'renewed' WHERE id = '{id}'");
        using var page = await browser.GetAsync("/admin/login/mfa");

        Assert.Equal(Again, Browser.Target(page));
    }

    [Fact]
    public async Task A_pending_cookie_saved_before_the_totp_post_does_not_work_after_the_sign_in()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = await PasswordStepAsync(host);
        var saved = browser.Cookies[Pending];
        using var page = await browser.GetAsync("/admin/login/mfa");
        var form = Browser.HiddenFields(await page.Content.ReadAsStringAsync());
        form["Code"] = host.Code(secret);
        using var signIn = await browser.PostAsync("/admin/login/mfa", form);
        Assert.Equal("/admin/", Browser.Target(signIn));

        // The copy, with a code of a later step, in a second browser.
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var copy = host.NewBrowser();
        copy.Cookies[Pending] = saved;
        using var replayPage = await copy.GetAsync("/admin/login/mfa");

        Assert.Equal(Again, Browser.Target(replayPage));
        Assert.Null(copy.Cookie("__Secure-AdminKit"));
    }

    [Fact]
    public async Task Of_two_pending_sign_ins_of_one_admin_only_the_later_one_works()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var first = await PasswordStepAsync(host);
        using var second = await PasswordStepAsync(host);

        using var firstPage = await first.GetAsync("/admin/login/mfa");
        using var secondPost = await second.SubmitAsync("/admin/login/mfa", ("Code", host.Code(secret)));

        Assert.Equal(Again, Browser.Target(firstPage));
        Assert.Equal("/admin/", Browser.Target(secondPost));
    }

    [Fact]
    public async Task A_pending_cookie_opens_only_the_page_of_its_step()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.EnableTotpAsync(await host.CreateAdminAsync());
        await host.CreateAdminAsync("new@example.com");
        using var mfa = await PasswordStepAsync(host);
        using var enroll = await PasswordStepAsync(host, "new@example.com");
        Assert.Equal(HttpStatusCode.OK, (await enroll.GetAsync("/admin/login/enroll")).StatusCode);

        using var mfaOnEnroll = await mfa.GetAsync("/admin/login/enroll");
        using var enrollOnMfa = await enroll.GetAsync("/admin/login/mfa");

        Assert.Equal(Again, Browser.Target(mfaOnEnroll));
        Assert.Equal(Again, Browser.Target(enrollOnMfa));
    }

    [Fact]
    public async Task The_totp_step_without_the_password_step_goes_back_to_login()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = host.NewBrowser();
        using var login = await browser.GetAsync("/admin/login");
        var form = Browser.HiddenFields(await login.Content.ReadAsStringAsync());
        form["_handler"] = "adminkit-mfa";
        form["Code"] = host.Code(secret);

        using var post = await browser.PostAsync("/admin/login/mfa", form);

        Assert.Equal(Again, Browser.Target(post));
        Assert.Null(browser.Cookie("__Secure-AdminKit"));
    }

    [Fact]
    public async Task The_pending_cookie_of_admin_a_cannot_complete_with_the_code_of_admin_b()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.EnableTotpAsync(await host.CreateAdminAsync());
        var secretB = await host.EnableTotpAsync(await host.CreateAdminAsync("b@example.com"));
        using var browser = await PasswordStepAsync(host);

        using var post = await browser.SubmitAsync("/admin/login/mfa", ("Code", host.Code(secretB)));

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        Assert.Null(browser.Cookie("__Secure-AdminKit"));
    }

    [Fact]
    public async Task The_pending_cookie_alone_is_not_a_session()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = await PasswordStepAsync(host);

        using var page = await browser.GetAsync("/admin/");
        using var hub = await browser.PostAsync("/admin/_blazor/negotiate?negotiateVersion=1", [], r => r.Headers.Add("Origin", SignInHost.Origin));

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith("/admin/login", Browser.Target(page), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, hub.StatusCode);
    }

    [Fact]
    public async Task A_pending_cookie_is_http_only_secure_strict_and_scoped_to_the_admin()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = host.NewBrowser();
        using var page = await browser.GetAsync("/admin/login");
        var form = Browser.HiddenFields(await page.Content.ReadAsStringAsync());
        form["Email"] = "owner@example.com";
        form["Password"] = SignInHost.Password;

        using var response = await browser.PostAsync("/admin/login", form);
        var header = response.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith(Pending + "=", StringComparison.Ordinal) && !h.StartsWith(Pending + "=;", StringComparison.Ordinal));

        Assert.Contains("path=/admin", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", header, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<Browser> PasswordStepAsync(SignInHost host, string email = "owner@example.com")
    {
        var browser = host.NewBrowser();
        using var response = await browser.SubmitAsync("/admin/login", ("Email", email), ("Password", SignInHost.Password));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }
}
