using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AdminKit.Auth;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>The sign-in pages end to end, through HTTP with real forms and antiforgery tokens.</summary>
public sealed partial class SignInFlowTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task First_sign_in_enrolls_mfa_shows_recovery_codes_and_signs_in_with_mfa()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        using var browser = host.NewBrowser();

        using var password = await browser.SubmitAsync("/admin/login?ReturnUrl=%2Fadmin%2Fsettings", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        Assert.Equal("/admin/login/enroll", Browser.Target(password));
        Assert.NotNull(browser.Cookie(AdminSignInService.PendingCookieName));
        Assert.Null(browser.Cookie("__Secure-AdminKit"));

        using var page = await browser.GetAsync("/admin/login/enroll");
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("<svg", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<?xml", html, StringComparison.Ordinal);
        Assert.True(page.Headers.CacheControl?.NoStore);
        var secret = Base32.Decode(TotpKey().Match(html).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal));

        using var confirm = await browser.SubmitAsync("/admin/login/enroll", ("Code", host.Code(secret)));
        var done = await confirm.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal(10, RecoveryCode().Count(done));
        Assert.Contains("href=\"/admin/settings\"", done, StringComparison.Ordinal);
        Assert.NotNull(browser.Cookie("__Secure-AdminKit"));
        Assert.Null(browser.Cookie(AdminSignInService.PendingCookieName));

        var context = await ContextAsync(browser);
        Assert.Equal(id.ToString(), context.GetProperty("id").GetString());
        Assert.True(context.GetProperty("mfa").GetBoolean());
        Assert.True(await host.ScalarAsync<bool>($"SELECT mfa_enabled AND totp_pending_secret IS NULL AND pending_sign_in_hash IS NULL FROM admin.admins WHERE id = '{id}'"));

        // The second sign-in uses the TOTP step with the enrolled secret.
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var second = await host.SignInAsync("owner@example.com", secret);
        Assert.True((await ContextAsync(second)).GetProperty("mfa").GetBoolean());
    }

    [Fact]
    public async Task Without_required_mfa_an_admin_without_totp_signs_in_with_the_password_only()
    {
        await using var host = await SignInHost.CreateAsync(postgres, new Dictionary<string, string> { ["Mfa"] = "SensitivePermissionsOnly" });
        await host.CreateAdminAsync();
        using var browser = host.NewBrowser();

        using var response = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));

        Assert.Equal("/admin/", Browser.Target(response));
        Assert.False((await ContextAsync(browser)).GetProperty("mfa").GetBoolean());
    }

    [Fact]
    public async Task Every_failed_password_step_gives_the_same_page_and_message()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        var inactive = await host.CreateAdminAsync("inactive@example.com");
        await host.ExecuteAsync($"UPDATE admin.admins SET is_active = false WHERE id = '{inactive}'");
        var locked = await host.CreateAdminAsync("locked@example.com");
        await host.ExecuteAsync($"UPDATE admin.admins SET lockout_end = now() + interval '1 hour' WHERE id = '{locked}'");

        var bodies = new List<(HttpStatusCode Status, string Message)>();
        foreach (var (email, password) in new[]
        {
            ("owner@example.com", "wrong password value"),
            ("nobody@example.com", SignInHost.Password),
            ("inactive@example.com", SignInHost.Password),
            ("locked@example.com", SignInHost.Password),
        })
        {
            using var browser = host.NewBrowser();
            using var response = await browser.SubmitAsync("/admin/login", ("Email", email), ("Password", password));
            var html = await response.Content.ReadAsStringAsync();
            bodies.Add((response.StatusCode, ErrorMessage().Match(html).Value));
            Assert.Null(browser.Cookie(AdminSignInService.PendingCookieName));
            Assert.Null(browser.Cookie("__Secure-AdminKit"));
        }

        Assert.All(bodies, b => Assert.Equal(HttpStatusCode.OK, b.Status));
        Assert.Single(bodies.Select(b => b.Message).Distinct());
        Assert.Contains("The email or password is not correct", bodies[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_recovery_code_signs_in_once_and_shows_the_codes_left()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        await host.EnableTotpAsync(id);
        var codes = await host.AddRecoveryCodesAsync(id);
        using var browser = host.NewBrowser();
        using var password = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));

        using var recovery = await browser.SubmitAsync("/admin/login/recovery", ("Code", codes[0].ToLowerInvariant().Replace('-', ' ')));
        var html = await recovery.Content.ReadAsStringAsync();

        Assert.Contains("Recovery codes left: 9.", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/\"", html, StringComparison.Ordinal);
        Assert.True((await ContextAsync(browser)).GetProperty("mfa").GetBoolean());

        using var again = host.NewBrowser();
        using var password2 = await again.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        using var reuse = await again.SubmitAsync("/admin/login/recovery", ("Code", codes[0]));
        Assert.Contains("The code is not correct.", await reuse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(again.Cookie("__Secure-AdminKit"));
    }

    [Fact]
    public async Task An_unreadable_totp_secret_gives_the_generic_message_and_a_recovery_code_leads_to_a_new_enrollment()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        await host.SetUnreadableTotpSecretAsync(id);
        var codes = await host.AddRecoveryCodesAsync(id);
        using var browser = host.NewBrowser();
        using var password = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));

        using var mfa = await browser.SubmitAsync("/admin/login/mfa", ("Code", "123456"));
        var html = await mfa.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, mfa.StatusCode);
        Assert.Contains("The code is not correct.", html, StringComparison.Ordinal);
        Assert.Contains("href=\"login/recovery\"", html, StringComparison.Ordinal);

        using var recovery = await browser.SubmitAsync("/admin/login/recovery", ("Code", codes[0]));
        Assert.Equal("/admin/login/enroll", Browser.Target(recovery));
        Assert.Null(browser.Cookie("__Secure-AdminKit"));

        using var page = await browser.GetAsync("/admin/login/enroll");
        var secret = Base32.Decode(TotpKey().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal));
        using var confirm = await browser.SubmitAsync("/admin/login/enroll", ("Code", host.Code(secret)));
        Assert.Equal(10, RecoveryCode().Count(await confirm.Content.ReadAsStringAsync()));
        Assert.True((await ContextAsync(browser)).GetProperty("mfa").GetBoolean());
    }

    [Fact]
    public async Task Wrong_codes_lock_the_account_and_the_locked_mfa_step_goes_back_to_login()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        using var browser = host.NewBrowser();
        using var password = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));

        for (var i = 0; i < 4; i++)
        {
            using var wrong = await browser.SubmitAsync("/admin/login/mfa", ("Code", "000000"));
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        }

        using var locked = await browser.SubmitAsync("/admin/login/mfa", ("Code", host.Code(secret)));

        Assert.Equal("/admin/login?signin=again", Browser.Target(locked));
        Assert.Null(browser.Cookie("__Secure-AdminKit"));
        Assert.Null(browser.Cookie(AdminSignInService.PendingCookieName));
    }

    [Fact]
    public async Task A_totp_code_is_accepted_once()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var code = host.Code(secret);
        using var first = await host.SignInAsync("owner@example.com", secret);

        using var browser = host.NewBrowser();
        using var password = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        using var replay = await browser.SubmitAsync("/admin/login/mfa", ("Code", code));

        Assert.Contains("Wait for a new code.", await replay.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(browser.Cookie("__Secure-AdminKit"));
    }

    [Fact]
    public async Task Sign_out_is_a_post_with_antiforgery_and_a_get_never_signs_out()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        using var browser = await host.SignInAsync("owner@example.com", await host.EnableTotpAsync(id));

        using var get = await browser.GetAsync("/admin/logout");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.NotNull(browser.Cookie("__Secure-AdminKit"));
        using var stillSignedIn = await browser.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.OK, stillSignedIn.StatusCode);

        using var noToken = await browser.PostAsync("/admin/logout", [new("_handler", "adminkit-logout")]);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.NotNull(browser.Cookie("__Secure-AdminKit"));

        using var post = await browser.SubmitAsync("/admin/logout");
        Assert.Equal("/admin/login", Browser.Target(post));
        Assert.Null(browser.Cookie("__Secure-AdminKit"));
        using var after = await browser.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    [Fact]
    public async Task Sign_out_ends_the_other_tabs_of_the_browser_at_the_next_stamp_check()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        using var tab1 = await host.SignInAsync("owner@example.com", await host.EnableTotpAsync(id));
        using var tab2 = host.NewBrowser();
        foreach (var (name, value) in tab1.Cookies)
        {
            tab2.Cookies[name] = value;
        }

        var stamp = await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{id}'");
        using var signOut = await tab1.SubmitAsync("/admin/logout");
        Assert.NotEqual(stamp, await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{id}'"));

        host.Time.Advance(TimeSpan.FromSeconds(61));
        using var page = await tab2.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Null(tab2.Cookie("__Secure-AdminKit"));
    }

    [Theory]
    [InlineData("//evil.example")]
    [InlineData("https://evil.example/admin/")]
    [InlineData("/\\evil.example")]
    [InlineData("/admin/..%2F..%2Fx")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/administrator")]
    public async Task A_return_url_outside_the_admin_gives_the_dashboard(string returnUrl)
    {
        await using var host = await SignInHost.CreateAsync(postgres, new Dictionary<string, string> { ["Mfa"] = "SensitivePermissionsOnly" });
        await host.CreateAdminAsync();
        using var browser = host.NewBrowser();

        using var response = await browser.SubmitAsync("/admin/login?ReturnUrl=" + Uri.EscapeDataString(returnUrl), ("Email", "owner@example.com"), ("Password", SignInHost.Password));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://localhost/admin/", response.Headers.Location!.IsAbsoluteUri ? response.Headers.Location.AbsoluteUri : "https://localhost" + response.Headers.Location);
    }

    [Fact]
    public async Task The_return_url_survives_the_mfa_step_in_the_pending_cookie()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        using var browser = host.NewBrowser();
        using var password = await browser.SubmitAsync("/admin/login?ReturnUrl=%2Fadmin%2Fusers%3Fpage%3D2", ("Email", "owner@example.com"), ("Password", SignInHost.Password));

        using var mfa = await browser.SubmitAsync("/admin/login/mfa", ("Code", host.Code(secret)));

        Assert.Equal("/admin/users?page=2", Browser.Target(mfa));
    }

    [Fact]
    public async Task Csrf_a_post_without_a_token_or_with_the_token_of_another_browser_gets_400()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        using var attacker = host.NewBrowser();
        using var attackerPage = await attacker.GetAsync("/admin/login");
        var attackerForm = Browser.HiddenFields(await attackerPage.Content.ReadAsStringAsync());
        using var victim = host.NewBrowser();
        using var victimPage = await victim.GetAsync("/admin/login");

        using var noToken = await victim.PostAsync("/admin/login", [new("_handler", "adminkit-login"), new("Email", "owner@example.com"), new("Password", SignInHost.Password)]);
        attackerForm["Email"] = "owner@example.com";
        attackerForm["Password"] = SignInHost.Password;
        using var otherToken = await victim.PostAsync("/admin/login", attackerForm);

        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, otherToken.StatusCode);
        Assert.Null(victim.Cookie(AdminSignInService.PendingCookieName));
    }

    [GeneratedRegex("<p class=\"adminkit-signin-error\"[^>]*>[^<]*</p>")]
    private static partial Regex ErrorMessage();

    [Fact]
    public async Task A_new_enrollment_shows_a_new_key_so_a_key_seen_with_only_the_password_never_becomes_live()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.CreateAdminAsync();

        // The attacker knows only the password: starts the enrollment, copies the key, does not confirm.
        using var attacker = host.NewBrowser();
        using var attackerPassword = await attacker.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        var attackerKey = await EnrollmentKeyAsync(attacker);
        Assert.Equal(attackerKey, await EnrollmentKeyAsync(attacker));

        // Later the real admin signs in and gets another key.
        using var admin = host.NewBrowser();
        using var adminPassword = await admin.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        var adminKey = await EnrollmentKeyAsync(admin);
        Assert.NotEqual(attackerKey, adminKey);

        using var withAttackerCode = await admin.SubmitAsync("/admin/login/enroll", ("Code", host.Code(attackerKey)));
        Assert.Contains("The code is not correct.", await withAttackerCode.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(admin.Cookie("__Secure-AdminKit"));

        using var withOwnCode = await admin.SubmitAsync("/admin/login/enroll", ("Code", host.Code(adminKey)));
        Assert.Equal(10, RecoveryCode().Count(await withOwnCode.Content.ReadAsStringAsync()));

        // The attacker's key does not sign in.
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var again = host.NewBrowser();
        using var againPassword = await again.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        using var mfa = await again.SubmitAsync("/admin/login/mfa", ("Code", host.Code(attackerKey)));
        Assert.Null(again.Cookie("__Secure-AdminKit"));
    }

    private static async Task<byte[]> EnrollmentKeyAsync(Browser browser)
    {
        using var page = await browser.GetAsync("/admin/login/enroll");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        return Base32.Decode(TotpKey().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal));
    }

    internal static async Task<JsonElement> ContextAsync(Browser browser)
    {
        using var response = await browser.GetAsync("/admin/test/context");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    [GeneratedRegex("<code class=\"adminkit-totp-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex TotpKey();

    [GeneratedRegex("<li><code>[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}</code></li>")]
    private static partial Regex RecoveryCode();
}
