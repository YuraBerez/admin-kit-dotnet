using System.Net;
using System.Text.RegularExpressions;
using AdminKit.Auth;
using AdminKit.Cli;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Audit;

/// <summary>The sign-in, account and command-line entries reach <c>admin.audit_entries</c>.</summary>
public sealed partial class AuditWiringTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Email = "owner@example.com";
    private const string Ip = "192.0.2.10";

    [Fact]
    public async Task Cli_commands_write_one_row_each_as_the_cli_actor_without_an_ip()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        Assert.Equal(0, (await host.RunAsync(TestInput.None, "setup-token")).ExitCode);
        await host.CreateAdminAsync(Email);
        Assert.Equal(0, (await host.RunAsync(TestInput.None, "unlock", "--email", Email)).ExitCode);
        Assert.Equal(0, (await host.RunAsync(TestInput.None, "reset-mfa", "--email", Email)).ExitCode);
        Assert.Equal(0, (await host.RunAsync(TestInput.Environment(AdminAccountCommands.ResetPasswordVariable, "a different long passphrase"), "reset-password", "--email", Email)).ExitCode);

        // A command that changes nothing writes no row.
        Assert.Equal(1, (await host.RunAsync(TestInput.None, "unlock", "--email", "nobody@example.com")).ExitCode);

        var rows = await RowsAsync(host.ScalarAsync<string>);
        Assert.Equal(
            [
                "setup.token.create|succeeded|system|system:cli|system:cli|token||",
                "admins.create|succeeded|system|system:cli|system:cli|admin|source=cli|",
                "admins.unlock|succeeded|system|system:cli|system:cli|admin||",
                "admins.mfa.reset|succeeded|system|system:cli|system:cli|admin||",
                "admins.password.reset|succeeded|system|system:cli|system:cli|admin||",
            ],
            rows);
    }

    [Fact]
    public async Task Failed_sign_ins_and_the_lockout_have_the_client_ip()
    {
        await using var host = await SignInHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync(Email);

        for (var i = 0; i < 5; i++)
        {
            using var browser = host.NewBrowser();
            using var wrong = await browser.SubmitAsync("/admin/login", ("Email", Email), ("Password", "wrong password " + i));
        }

        var rows = await RowsAsync(host.ScalarAsync<string>, "action LIKE 'auth.%'");
        Assert.Equal(6, rows.Count);
        Assert.All(rows.Take(5), r => Assert.Equal($"auth.sign_in|failed|anonymous|anonymous|anonymous|admin|password|{Ip}", r));
        Assert.Equal($"auth.locked_out|succeeded|anonymous|anonymous|anonymous|admin||{Ip}", rows[5]);
        Assert.Equal(6L, await host.ScalarAsync<long>($"SELECT count(*) FROM admin.audit_entries WHERE target_id = '{id}' AND action LIKE 'auth.%'"));
    }

    // The four call sites that #6 fixed (decision Q9): the admin is the actor, with its display
    // name, and the enrollment action is admins.mfa.enroll. The rows hold no secret.
    [Fact]
    public async Task Sign_in_sign_out_and_enrollment_rows_have_the_admin_as_the_actor_and_no_secret()
    {
        await using var host = await SignInHost.CreateAsync(postgres, new Dictionary<string, string> { ["Mfa"] = "SensitivePermissionsOnly" });
        var id = await host.CreateAdminAsync(Email);
        var name = await host.ScalarAsync<string>($"SELECT display_name FROM admin.admins WHERE id = '{id}'");
        var actor = $"admin|{id}|{name}";

        using (var browser = host.NewBrowser())
        {
            using var signIn = await browser.SubmitAsync("/admin/login", ("Email", Email), ("Password", SignInHost.Password));
            Assert.Equal("/admin/", Browser.Target(signIn));
            using var signOut = await browser.SubmitAsync("/admin/logout");
            Assert.Equal("/admin/login", Browser.Target(signOut));
        }

        await using var required = await SignInHost.CreateAsync(postgres);
        var enrollId = await required.CreateAdminAsync(Email);
        var enrollName = await required.ScalarAsync<string>($"SELECT display_name FROM admin.admins WHERE id = '{enrollId}'");
        using (var browser = required.NewBrowser())
        {
            using var password = await browser.SubmitAsync("/admin/login", ("Email", Email), ("Password", SignInHost.Password));
            Assert.Equal("/admin/login/enroll", Browser.Target(password));
            using var page = await browser.GetAsync("/admin/login/enroll");
            var secret = Base32.Decode(TotpKey().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal));
            using var wrong = await browser.SubmitAsync("/admin/login/enroll", ("Code", WrongCode(required.Code(secret))));
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
            using var confirm = await browser.SubmitAsync("/admin/login/enroll", ("Code", required.Code(secret)));
            Assert.NotNull(browser.Cookie("__Secure-AdminKit"));
        }

        Assert.Equal(
            [$"auth.sign_in|succeeded|{actor}|admin|pwd|{Ip}", $"auth.sign_out|succeeded|{actor}|admin||{Ip}"],
            await RowsAsync(host.ScalarAsync<string>, "action LIKE 'auth.%'"));
        var enrollActor = $"admin|{enrollId}|{enrollName}";
        Assert.Equal(
            [$"admins.mfa.enroll|failed|{enrollActor}|admin|totp|{Ip}", $"admins.mfa.enroll|succeeded|{enrollActor}|admin||{Ip}"],
            await RowsAsync(required.ScalarAsync<string>, "action LIKE 'admins.mfa.%'"));

        var stored = await required.ScalarAsync<string>(
            "SELECT coalesce(string_agg(concat_ws('|', before::text, after::text, reason, target_id, actor_name), '|'), '') FROM admin.audit_entries");
        Assert.DoesNotContain(SignInHost.Password, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", stored, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(SixDigits(), stored);
    }

    [Fact]
    public async Task A_failed_sign_in_stays_when_the_caller_fails_later_and_a_check_in_an_open_unit_writes_nothing()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync(Email);
        var unit = host.Host.Services.GetRequiredService<IAdminUnitOfWork>();

        var result = await host.Credentials.CheckPasswordAsync(Email, "wrong password", default);
        await Assert.ThrowsAsync<TimeoutException>(() => unit.ExecuteAsync<int>(_ => throw new TimeoutException("caller fails after the check")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => unit.ExecuteAsync(ct => host.Credentials.CheckPasswordAsync(Email, "another wrong one", ct)));

        Assert.Equal(CredentialOutcome.Failed, result.Outcome);
        Assert.Equal(["auth.sign_in|failed|anonymous|anonymous|anonymous|admin|password|"], await RowsAsync(host.ScalarAsync<string>, "action LIKE 'auth.%'"));
    }

    private static async Task<List<string>> RowsAsync(Func<string, Task<string>> scalar, string where = "true") =>
        [.. (await scalar(
            $"SELECT coalesce(string_agg(concat_ws('|', action, outcome, actor_kind, actor_id, actor_name, target_type, coalesce(reason, ''), coalesce(host(ip), '')), E'\\n' ORDER BY id), '') FROM admin.audit_entries WHERE {where}"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    private static string WrongCode(string code) => code == "000000" ? "111111" : "000000";

    [GeneratedRegex("<code class=\"adminkit-totp-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex TotpKey();

    [GeneratedRegex(@"\b\d{6}\b")]
    private static partial Regex SixDigits();
}
