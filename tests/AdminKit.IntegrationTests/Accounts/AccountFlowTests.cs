using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using AdminKit.Accounts;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Cli;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.IntegrationTests.SignIn;
using AdminKit.Security;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Accounts;

/// <summary>The link, step-up and profile pages end to end, through HTTP with real forms and antiforgery tokens.</summary>
public sealed partial class AccountFlowTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string NewPassword = "a brand new passphrase here";

    [Fact]
    public async Task An_invitation_is_accepted_in_two_steps_and_the_new_admin_enrolls_mfa()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var owner = await host.CreateAdminAsync();
        var token = await InviteAsync(host, owner);
        using var browser = host.NewBrowser();

        using var first = await browser.GetAsync("/admin/invite");
        var page = await first.Content.ReadAsStringAsync();
        Assert.Contains("data-adminkit-token", page, StringComparison.Ordinal);
        Assert.DoesNotContain("new@example.com", page, StringComparison.Ordinal);
        Assert.True(first.Headers.CacheControl?.NoStore);
        Assert.True(page.Contains("adminkit-token", StringComparison.Ordinal), page);

        using var step1 = await browser.SubmitAsync("/admin/invite", ("Token", token));
        var form = await step1.Content.ReadAsStringAsync();
        Assert.Contains("value=\"new@example.com\"", form, StringComparison.Ordinal);
        var fields = Browser.HiddenFields(form);
        Assert.Equal(token, fields["Token"]);
        fields["DisplayName"] = "New Admin";
        fields["Password"] = NewPassword;
        fields["PasswordAgain"] = NewPassword;

        using var accept = await browser.PostAsync("/admin/invite", fields);
        Assert.Equal("/admin/login/enroll", Browser.Target(accept));
        Assert.NotNull(browser.Cookie(AdminSignInService.PendingCookieName));
        Assert.Null(browser.Cookie("__Secure-AdminKit"));
        using var enroll = await browser.GetAsync("/admin/login/enroll");
        Assert.Contains("<svg", await enroll.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // The same form again (a replay of the step 2 POST).
        using var replay = host.NewBrowser();
        using var replayPage = await replay.GetAsync("/admin/invite");
        var replayFields = Browser.HiddenFields(await replayPage.Content.ReadAsStringAsync());
        fields["__RequestVerificationToken"] = replayFields["__RequestVerificationToken"];
        using var again = await replay.PostAsync("/admin/invite", fields);
        Assert.Contains("This invitation is no longer valid.", await again.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins WHERE normalized_email = 'NEW@EXAMPLE.COM'"));
    }

    [Fact]
    public async Task A_wrong_token_and_a_token_revoked_between_the_steps_give_the_uniform_message()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var owner = await host.CreateAdminAsync();
        var token = await InviteAsync(host, owner);
        using var browser = host.NewBrowser();

        using var wrong = await browser.SubmitAsync("/admin/invite", ("Token", AdminSecrets.CreateToken().Token));
        Assert.Contains("This invitation is no longer valid.", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var step1 = await browser.SubmitAsync("/admin/invite", ("Token", token));
        var fields = Browser.HiddenFields(await step1.Content.ReadAsStringAsync());
        await host.ExecuteAsync("UPDATE admin.admin_invitations SET revoked_at = now()");
        fields["DisplayName"] = "New Admin";
        fields["Password"] = NewPassword;
        fields["PasswordAgain"] = NewPassword;
        using var accept = await browser.PostAsync("/admin/invite", fields);

        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        Assert.Contains("This invitation is no longer valid.", await accept.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins"));
    }

    [Fact]
    public async Task Setup_is_404_while_an_active_super_admin_exists_also_for_a_post_with_a_valid_antiforgery_token()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        using var browser = host.NewBrowser();

        using var get = await browser.GetAsync("/admin/setup");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);

        using var login = await browser.GetAsync("/admin/login");
        var fields = Browser.HiddenFields(await login.Content.ReadAsStringAsync());
        fields["_handler"] = "adminkit-setup";
        fields["Token"] = "anything";
        fields["Email"] = "second@example.com";
        fields["DisplayName"] = "Second";
        fields["Password"] = NewPassword;
        fields["PasswordAgain"] = NewPassword;
        using var post = await browser.PostAsync("/admin/setup", fields);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins"));
    }

    [Fact]
    public async Task Setup_with_a_token_from_the_command_line_creates_the_super_admin_and_starts_its_enrollment()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await AdminKitCommandRunner.RunAsync(host.Factory.Services, ["admin-kit", "setup-token"], output, error, CancellationToken.None, TestInput.None));
        var token = output.ToString().Split('\n')[1].Trim();
        using var browser = host.NewBrowser();

        using var mismatch = await browser.SubmitAsync("/admin/setup", ("Token", token), ("Email", "first@example.com"), ("DisplayName", "First"), ("Password", NewPassword), ("PasswordAgain", "other"));
        Assert.Contains("The two passwords are not the same.", await mismatch.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var setup = await browser.SubmitAsync("/admin/setup", ("Token", token), ("Email", "first@example.com"), ("DisplayName", "First"), ("Password", NewPassword), ("PasswordAgain", NewPassword));

        Assert.Equal("/admin/login/enroll", Browser.Target(setup));
        Assert.True(await host.ScalarAsync<bool>($"SELECT EXISTS (SELECT 1 FROM admin.admin_roles r JOIN admin.admins a ON a.id = r.admin_id WHERE a.normalized_email = 'FIRST@EXAMPLE.COM' AND r.role_id = '{AdminBuiltInRoleIds.SuperAdmin}')"));
        using var after = await browser.GetAsync("/admin/setup");
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    [Fact]
    public async Task A_reset_link_sets_a_new_password_that_signs_in_and_works_once()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var owner = await host.CreateAdminAsync();
        var target = await host.CreateAdminAsync("target@example.com");
        await host.EnableTotpAsync(target);
        string token;
        using (var scope = As(host, owner))
        {
            token = (await scope.ServiceProvider.GetRequiredService<IAdminManagementService>().CreatePasswordResetAsync(target, await host.ScalarAsync<int>($"SELECT version FROM admin.admins WHERE id = '{target}'"))).Token;
        }

        using var browser = host.NewBrowser();
        using var step1 = await browser.SubmitAsync("/admin/reset-password", ("Token", token));
        var fields = Browser.HiddenFields(await step1.Content.ReadAsStringAsync());
        Assert.Contains("value=\"target@example.com\"", await step1.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        fields["Password"] = NewPassword;
        fields["PasswordAgain"] = NewPassword;
        using var reset = await browser.PostAsync("/admin/reset-password", fields);
        Assert.Equal("/admin/login?signin=reset", Browser.Target(reset));

        using var reuse = await browser.SubmitAsync("/admin/reset-password", ("Token", token));
        Assert.Contains("This link is no longer valid.", await reuse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var login = host.NewBrowser();
        using var signIn = await login.SubmitAsync("/admin/login", ("Email", "target@example.com"), ("Password", NewPassword));
        Assert.Equal("/admin/login/mfa", Browser.Target(signIn));
    }

    [Theory]
    [InlineData("/admin/invite", false)]
    [InlineData("/admin/reset-password", false)]
    [InlineData("/admin/setup", false)]
    [InlineData("/admin/step-up", true)]
    [InlineData("/admin/profile", true)]
    [InlineData("/admin/profile/mfa", true)]
    public async Task Every_form_needs_an_antiforgery_token(string url, bool signedIn)
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var browser = signedIn ? await host.SignInAsync("owner@example.com", await host.EnableTotpAsync(id)) : host.NewBrowser();
        using (browser)
        {
            var stamp = await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{id}'");
            foreach (var handler in new[] { "adminkit-invite", "adminkit-reset", "adminkit-setup", "adminkit-step-up", "adminkit-profile-sessions", "adminkit-profile-password", "adminkit-mfa-verify" })
            {
                using var response = await browser.PostAsync(url, [new("_handler", handler), new("Code", "123456"), new("CurrentPassword", SignInHost.Password), new("Password", SignInHost.Password)]);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            Assert.Equal(stamp, await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{id}'"));
        }
    }

    [Fact]
    public async Task A_sensitive_page_without_mfa_goes_to_the_step_up_which_adds_mfa_and_comes_back()
    {
        await using var host = await SignInHost.CreateAsync(postgres, new Dictionary<string, string> { ["Mfa"] = "SensitivePermissionsOnly" });
        var id = await host.CreateAdminAsync();
        using var browser = host.NewBrowser();
        using var password = await browser.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        using var other = host.NewBrowser();
        using var otherPassword = await other.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));

        using var admins = await browser.GetAsync("/admin/admins");
        Assert.Equal("/admin/step-up?ReturnUrl=%2Fadmin%2Fadmins", Browser.Target(admins));

        // No authenticator yet: the step-up sends the admin to the enrollment.
        using var noMfa = await browser.GetAsync("/admin/step-up?ReturnUrl=%2Fadmin%2Fadmins");
        Assert.Equal("/admin/profile/mfa?ReturnUrl=%2Fadmin%2Fadmins", Browser.Target(noMfa));

        var secret = await host.EnableTotpAsync(id);
        using var wrong = await browser.SubmitAsync("/admin/step-up?ReturnUrl=%2Fadmin%2Fadmins", ("Code", "000000"));
        Assert.Contains("The code is not correct.", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.False((await SignInFlowTests.ContextAsync(browser)).GetProperty("mfa").GetBoolean());

        var code = host.Code(secret);
        using var stepUp = await browser.SubmitAsync("/admin/step-up?ReturnUrl=%2Fadmin%2Fadmins", ("Code", code));
        Assert.Equal("/admin/admins", Browser.Target(stepUp));
        Assert.True((await SignInFlowTests.ContextAsync(browser)).GetProperty("mfa").GetBoolean());
        using var opened = await browser.GetAsync("/admin/admins");
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);

        // The same code in another session is a replay; a return URL outside the admin goes to the dashboard.
        using var replay = await other.SubmitAsync("/admin/step-up?ReturnUrl=%2F%2Fevil.example", ("Code", code));
        Assert.Contains("Wait for", await replay.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var evil = await other.SubmitAsync("/admin/step-up?ReturnUrl=%2F%2Fevil.example", ("Code", host.Code(secret)));
        Assert.Equal("/admin/", Browser.Target(evil));
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.audit_entries WHERE action = 'auth.step_up' AND outcome = 'failed' AND reason = 'replay'"));
    }

    [Fact]
    public async Task Reenrollment_needs_the_password_and_a_code_keeps_the_old_secret_until_the_confirm_and_ends_the_other_sessions()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var oldSecret = await host.EnableTotpAsync(id);
        using var browser = await host.SignInAsync("owner@example.com", oldSecret);
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var other = await host.SignInAsync("owner@example.com", oldSecret);
        host.Time.Advance(TimeSpan.FromSeconds(30));

        using var wrong = await browser.SubmitAsync("/admin/profile/mfa", ("Password", "wrong password value"), ("CurrentCode", host.Code(oldSecret)));
        Assert.Contains("The current password is not correct.", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        host.Time.Advance(TimeSpan.FromSeconds(30));

        using var verify = await browser.SubmitAsync("/admin/profile/mfa", ("Password", SignInHost.Password), ("CurrentCode", host.Code(oldSecret)));
        var step2 = await verify.Content.ReadAsStringAsync();
        Assert.Contains("<svg", step2, StringComparison.Ordinal);
        var newSecret = Base32.Decode(TotpKey().Match(step2).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal));
        Assert.NotEqual(oldSecret, newSecret);

        // Not confirmed yet: the old secret still signs in.
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using (var third = await host.SignInAsync("owner@example.com", oldSecret))
        {
        }

        host.Time.Advance(TimeSpan.FromSeconds(30));
        var fields = Browser.HiddenFields(step2);
        fields["Code"] = host.Code(newSecret);
        using var confirm = await browser.PostAsync("/admin/profile/mfa", fields);
        var done = await confirm.Content.ReadAsStringAsync();
        Assert.Equal(10, RecoveryCodeItem().Count(done));

        // The ticket is used up (the stamp changed).
        using var again = await browser.PostAsync("/admin/profile/mfa", fields);
        Assert.Contains("This step is no longer valid.", await again.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        host.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.True((await SignInFlowTests.ContextAsync(browser)).GetProperty("mfa").GetBoolean());
        using var ended = await other.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        Assert.StartsWith("/admin/login", Browser.Target(ended), StringComparison.Ordinal);

        using var oldLogin = host.NewBrowser();
        using var oldPassword = await oldLogin.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", SignInHost.Password));
        using var oldCode = await oldLogin.SubmitAsync("/admin/login/mfa", ("Code", host.Code(oldSecret)));
        Assert.Contains("The code is not correct.", await oldCode.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using (var withNew = await host.SignInAsync("owner@example.com", newSecret))
        {
        }
    }

    [Fact]
    public async Task Profile_changes_the_password_and_the_codes_and_signs_out_the_other_sessions_but_not_this_one()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        using var browser = await host.SignInAsync("owner@example.com", secret);
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var other = await host.SignInAsync("owner@example.com", secret);

        using var wrong = await SubmitFormAsync(browser, "/admin/profile", "adminkit-profile-password", ("CurrentPassword", "not the password"), ("NewPassword", NewPassword), ("NewPasswordAgain", NewPassword));
        Assert.Contains("The current password is not correct.", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var weak = await SubmitFormAsync(browser, "/admin/profile", "adminkit-profile-password", ("CurrentPassword", SignInHost.Password), ("NewPassword", "short"), ("NewPasswordAgain", "short"));
        Assert.Contains("at least 12 characters", await weak.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var changed = await SubmitFormAsync(browser, "/admin/profile", "adminkit-profile-password", ("CurrentPassword", SignInHost.Password), ("NewPassword", NewPassword), ("NewPasswordAgain", NewPassword));
        Assert.Contains("The password is changed.", await changed.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var codes = await SubmitFormAsync(browser, "/admin/profile", "adminkit-profile-codes", ("Code", host.Code(secret)));
        Assert.Equal(10, RecoveryCodeItem().Count(await codes.Content.ReadAsStringAsync()));
        Assert.Equal(10L, await host.ScalarAsync<long>($"SELECT count(*) FROM admin.admin_recovery_codes WHERE admin_id = '{id}'"));

        host.Time.Advance(TimeSpan.FromMinutes(2));
        using var ended = await other.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        Assert.True((await SignInFlowTests.ContextAsync(browser)).GetProperty("mfa").GetBoolean());

        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var third = host.NewBrowser();
        using var newLogin = await third.SubmitAsync("/admin/login", ("Email", "owner@example.com"), ("Password", NewPassword));
        Assert.Equal("/admin/login/mfa", Browser.Target(newLogin));
        using var mfa = await third.SubmitAsync("/admin/login/mfa", ("Code", host.Code(secret)));
        using var signOut = await SubmitFormAsync(browser, "/admin/profile", "adminkit-profile-sessions");
        Assert.Contains("Your other sessions end.", await signOut.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        host.Time.Advance(TimeSpan.FromMinutes(2));
        using var thirdEnded = await third.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, thirdEnded.StatusCode);
        using var stays = await browser.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.OK, stays.StatusCode);
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.audit_entries WHERE action = 'admins.password.change'"));
    }

    [Theory]
    [InlineData("sign-out-everywhere")]
    [InlineData("password-reset-link")]
    [InlineData("mfa-reset")]
    public async Task A_stolen_session_that_was_revoked_gets_no_new_cookie_from_a_profile_change(string revocation)
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var owner = await host.CreateAdminAsync();
        var target = await host.CreateAdminAsync("target@example.com");
        var secret = await host.EnableTotpAsync(target);
        using var victim = await host.SignInAsync("target@example.com", secret);
        using var thief = Copy(host, victim);
        using var form = await thief.GetAsync("/admin/profile");
        var token = WebUtility.HtmlDecode(AntiforgeryField().Match(await form.Content.ReadAsStringAsync()).Groups[1].Value);

        await RevokeAsync(host, owner, target, revocation);

        // Inside the stamp validation interval: the request still passes the cookie check.
        using var change = await thief.PostAsync("/admin/profile", new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["_handler"] = "adminkit-profile-name",
            ["DisplayName"] = "Taken Over",
        });

        Assert.Equal("/admin/login?signin=again", Browser.Target(change));
        Assert.Null(thief.Cookie("__Secure-AdminKit"));
        Assert.Equal("Target", await host.ScalarAsync<string>($"SELECT CASE WHEN display_name = 'Taken Over' THEN 'Taken Over' ELSE 'Target' END FROM admin.admins WHERE id = '{target}'"));
        Assert.Equal(1L, await host.ScalarAsync<long>($"SELECT count(*) FROM admin.audit_entries WHERE action = 'auth.session.revoked' AND target_id = '{target}' AND reason = 'stamp'"));
        using var after = await thief.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.StartsWith("/admin/login", Browser.Target(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stolen_session_that_was_revoked_gets_no_new_cookie_from_the_step_up()
    {
        await using var host = await SignInHost.CreateAsync(postgres, new Dictionary<string, string> { ["Mfa"] = "SensitivePermissionsOnly" });
        var owner = await host.CreateAdminAsync();
        await host.CreateAdminAsync("target@example.com");
        var target = await host.ScalarAsync<Guid>("SELECT id FROM admin.admins WHERE normalized_email = 'TARGET@EXAMPLE.COM'");
        using var victim = host.NewBrowser();
        using var password = await victim.SubmitAsync("/admin/login", ("Email", "target@example.com"), ("Password", SignInHost.Password));
        var secret = await host.EnableTotpAsync(target);
        using var thief = Copy(host, victim);
        using var page = await thief.GetAsync("/admin/step-up");
        var fields = Browser.HiddenFields(await page.Content.ReadAsStringAsync());

        await RevokeAsync(host, owner, target, "sign-out-everywhere");
        fields["Code"] = host.Code(secret);
        using var stepUp = await thief.PostAsync("/admin/step-up", fields);

        Assert.Equal("/admin/login?signin=again", Browser.Target(stepUp));
        Assert.Null(thief.Cookie("__Secure-AdminKit"));
        Assert.Equal(1L, await host.ScalarAsync<long>($"SELECT count(*) FROM admin.audit_entries WHERE action = 'auth.session.revoked' AND target_id = '{target}'"));
    }

    [Fact]
    public async Task A_stolen_session_that_was_revoked_cannot_confirm_a_reenrollment()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var owner = await host.CreateAdminAsync();
        var target = await host.CreateAdminAsync("target@example.com");
        var secret = await host.EnableTotpAsync(target);
        using var victim = await host.SignInAsync("target@example.com", secret);
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using var verify = await victim.SubmitAsync("/admin/profile/mfa", ("Password", SignInHost.Password), ("CurrentCode", host.Code(secret)));
        var step2 = await verify.Content.ReadAsStringAsync();
        var newSecret = Base32.Decode(TotpKey().Match(step2).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal));
        var stamp = await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{target}'");

        await RevokeAsync(host, owner, target, "sign-out-everywhere");
        var fields = Browser.HiddenFields(step2);
        fields["Code"] = host.Code(newSecret);
        using var confirm = await victim.PostAsync("/admin/profile/mfa", fields);

        Assert.Equal("/admin/login?signin=again", Browser.Target(confirm));
        Assert.Null(victim.Cookie("__Secure-AdminKit"));
        Assert.NotEqual(stamp, await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{target}'"));
        Assert.True(await host.ScalarAsync<bool>($"SELECT totp_pending_secret IS NOT NULL FROM admin.admins WHERE id = '{target}'"));
    }

    private static Browser Copy(SignInHost host, Browser browser)
    {
        var copy = host.NewBrowser();
        foreach (var (name, value) in browser.Cookies)
        {
            copy.Cookies[name] = value;
        }

        return copy;
    }

    private static async Task RevokeAsync(SignInHost host, Guid owner, Guid target, string revocation)
    {
        using var scope = As(host, owner);
        var admins = scope.ServiceProvider.GetRequiredService<IAdminManagementService>();
        var version = await host.ScalarAsync<int>($"SELECT version FROM admin.admins WHERE id = '{target}'");
        switch (revocation)
        {
            case "sign-out-everywhere":
                await admins.SignOutEverywhereAsync(target, version);
                break;
            case "password-reset-link":
                await admins.CreatePasswordResetAsync(target, version);
                break;
            default:
                await admins.ResetMfaAsync(target, version);
                break;
        }
    }

    // A page with more than one form: the antiforgery token and the form name of one form.
    private static async Task<HttpResponseMessage> SubmitFormAsync(Browser browser, string url, string formName, params (string Name, string Value)[] fields)
    {
        using var page = await browser.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = AntiforgeryField().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token), ["_handler"] = formName };
        foreach (var (name, value) in fields)
        {
            form[name] = value;
        }

        return await browser.PostAsync(url, form);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryField();

    private static async Task<string> InviteAsync(SignInHost host, Guid owner)
    {
        using var scope = As(host, owner);
        return (await scope.ServiceProvider.GetRequiredService<IAdminManagementService>().InviteAsync("new@example.com", new HashSet<Guid> { AdminBuiltInRoleIds.Manager })).Token;
    }

    private static IServiceScope As(SignInHost host, Guid adminId)
    {
        var scope = host.Factory.Services.CreateScope();
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, adminId.ToString()), new(AdminClaims.Amr, AdminClaims.Password), new(AdminClaims.Amr, AdminClaims.Mfa) };
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        return scope;
    }

    [GeneratedRegex("<code class=\"adminkit-totp-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex TotpKey();

    [GeneratedRegex("<li><code>[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}</code></li>")]
    private static partial Regex RecoveryCodeItem();
}
