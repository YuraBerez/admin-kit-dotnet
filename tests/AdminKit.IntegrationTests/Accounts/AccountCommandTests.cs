using System.Diagnostics;
using AdminKit.Auth;
using AdminKit.Cli;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Accounts;

public sealed class AccountCommandTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Email = "owner@example.com";
    private const string NewPassword = "a different long passphrase";

    [Fact]
    public async Task Create_superadmin_with_the_password_from_the_environment()
    {
        using var host = await AccountsHost.CreateAsync(postgres);

        var result = await host.RunAsync(
            TestInput.Environment(AdminAccountCommands.SuperAdminPasswordVariable, AccountsHost.Password),
            "create-superadmin", "--email", " Owner@Example.com ", "--display-name", "Owner Name");

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain(AccountsHost.Password, result.Output + result.Error, StringComparison.Ordinal);
        Assert.Equal(
            "Owner@Example.com|OWNER@EXAMPLE.COM|Owner Name|t|f|system:cli|0",
            await host.ScalarAsync<string>("""
                SELECT concat_ws('|', email, normalized_email, display_name, is_active, mfa_enabled, created_by, access_failed_count)
                FROM admin.admins
                """));
        var hash = await host.ScalarAsync<string>("SELECT password_hash FROM admin.admins");
        Assert.Equal(PasswordVerificationResult.Success, new AdminPasswordHasher().Verify(hash, AccountsHost.Password));
        Assert.Equal(7, Guid.Parse((await host.ScalarAsync<Guid>("SELECT id FROM admin.admins")).ToString()).Version);
    }

    [Fact]
    public async Task Create_superadmin_with_the_password_from_redirected_input_and_the_email_as_name()
    {
        using var host = await AccountsHost.CreateAsync(postgres);

        var result = await host.RunAsync(TestInput.Redirected(AccountsHost.Password + "\n"), "create-superadmin", "--email", Email);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Email, await host.ScalarAsync<string>("SELECT display_name FROM admin.admins"));
    }

    [Fact]
    public async Task Create_superadmin_when_one_exists_is_allowed()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();

        await host.CreateAdminAsync("second@example.com");

        Assert.Equal(2L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins"));
    }

    [Fact]
    public async Task Create_superadmin_with_an_existing_email_in_another_case_fails_with_1()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();

        var result = await host.RunAsync(TestInput.Environment(AdminAccountCommands.SuperAdminPasswordVariable, NewPassword), "create-superadmin", "--email", "OWNER@example.com");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("exists", result.Error, StringComparison.Ordinal);
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins"));
    }

    [Fact]
    public async Task Parallel_create_superadmin_with_one_email_creates_one_admin()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var input = TestInput.Environment(AdminAccountCommands.SuperAdminPasswordVariable, AccountsHost.Password);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => host.RunAsync(input, "create-superadmin", "--email", Email))));

        Assert.Equal(1, results.Count(r => r.ExitCode == 0));
        Assert.All(results.Where(r => r.ExitCode != 0), r => Assert.Equal(1, r.ExitCode));
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins"));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("unbelievable")]
    [InlineData("owner@example.com")]
    [InlineData("")]
    public async Task Create_superadmin_with_a_password_that_fails_the_policy_exits_with_1(string password)
    {
        using var host = await AccountsHost.CreateAsync(postgres);

        var result = await host.RunAsync(TestInput.Environment(AdminAccountCommands.SuperAdminPasswordVariable, password), "create-superadmin", "--email", Email);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins"));
    }

    [Fact]
    public async Task Create_superadmin_without_a_password_exits_with_1()
    {
        using var host = await AccountsHost.CreateAsync(postgres);

        var result = await host.RunAsync(TestInput.None, "create-superadmin", "--email", Email);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(AdminAccountCommands.SuperAdminPasswordVariable, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_superadmin_with_an_invalid_email_exits_with_2()
    {
        using var host = await AccountsHost.CreateAsync(postgres);

        var result = await host.RunAsync(TestInput.Environment(AdminAccountCommands.SuperAdminPasswordVariable, AccountsHost.Password), "create-superadmin", "--email", "owner");

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins"));
    }

    [Theory]
    [InlineData("create-superadmin", "--email", Email, "--password", "secret-value-123")]
    [InlineData("reset-password", "--email", Email, "--password=secret-value-123")]
    public async Task A_password_argument_exits_with_2_and_changes_nothing(params string[] args)
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        var before = await Row(host);

        var result = await host.RunAsync(TestInput.Environment(AdminAccountCommands.ResetPasswordVariable, NewPassword), args);

        Assert.Equal(2, result.ExitCode);
        Assert.DoesNotContain("secret-value-123", result.Error, StringComparison.Ordinal);
        Assert.Equal(before, await Row(host));
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admins"));
    }

    [Fact]
    public async Task Setup_token_without_an_active_admin_prints_a_single_use_token()
    {
        using var host = await AccountsHost.CreateAsync(postgres);

        var first = await host.RunAsync(TestInput.None, "setup-token");
        var second = await host.RunAsync(TestInput.None, "setup-token", "--expires", "2h");

        Assert.Equal(0, first.ExitCode);
        Assert.Equal(0, second.ExitCode);
        var token = Token(second.Output);
        Assert.Equal(
            $"setup|{Convert.ToHexStringLower(AdminSecrets.HashToken(token))}|system:cli|02:00:00|t|null",
            await host.ScalarAsync<string>("""
                SELECT concat_ws('|', purpose, encode(token_hash, 'hex'), created_by, (expires_at - created_at)::text, used_at IS NULL, coalesce(admin_id::text, 'null'))
                FROM admin.admin_tokens WHERE used_at IS NULL
                """));
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_tokens WHERE used_at IS NULL"));
        Assert.Contains("/setup", second.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Setup_token_with_an_active_admin_exits_with_1()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();

        var result = await host.RunAsync(TestInput.None, "setup-token");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_tokens"));
    }

    [Fact]
    public async Task Setup_token_with_only_a_deactivated_admin_works()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET is_active = false RETURNING 1) SELECT count(*)::int FROM u");

        Assert.Equal(0, (await host.RunAsync(TestInput.None, "setup-token")).ExitCode);
    }

    [Fact]
    public async Task Unlock_clears_the_lockout_and_keeps_the_stamp()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET access_failed_count = 5, lockout_end = now() + interval '1 hour' RETURNING 1) SELECT count(*)::int FROM u");
        var stamp = await host.ScalarAsync<string>("SELECT security_stamp FROM admin.admins");

        var result = await host.RunAsync(TestInput.None, "unlock", "--email", "OWNER@example.com");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"0||{stamp}|1", await host.ScalarAsync<string>("SELECT concat_ws('|', access_failed_count, coalesce(lockout_end::text, ''), security_stamp, version) FROM admin.admins"));
    }

    [Theory]
    [InlineData("unlock")]
    [InlineData("reset-mfa")]
    [InlineData("reset-password")]
    public async Task Unknown_email_exits_with_1(string command)
    {
        using var host = await AccountsHost.CreateAsync(postgres);

        var result = await host.RunAsync(TestInput.Environment(AdminAccountCommands.ResetPasswordVariable, NewPassword), command, "--email", "nobody@example.com");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("no admin has this email", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_mfa_removes_the_authenticator_and_the_codes_and_renews_the_stamp()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        await host.CreateAdminAsync("other@example.com");
        await host.EnableTotpAsync(id);
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET totp_pending_secret = '\\x01', totp_last_time_step = 42 RETURNING 1) SELECT count(*)::int FROM u");
        await host.AddRecoveryCodesAsync(id);
        var other = await host.ScalarAsync<Guid>("SELECT id FROM admin.admins WHERE email = 'other@example.com'");
        await host.AddRecoveryCodesAsync(other);
        var stamp = await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{id}'");

        var result = await host.RunAsync(TestInput.None, "reset-mfa", "--email", Email);

        Assert.Equal(0, result.ExitCode);
        Assert.True(await host.ScalarAsync<bool>($"""
            SELECT totp_secret IS NULL AND totp_pending_secret IS NULL AND totp_last_time_step IS NULL AND NOT mfa_enabled
            FROM admin.admins WHERE id = '{id}'
            """));
        Assert.NotEqual(stamp, await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{id}'"));
        Assert.Equal(0L, await host.ScalarAsync<long>($"SELECT count(*) FROM admin.admin_recovery_codes WHERE admin_id = '{id}'"));
        Assert.Equal(10L, await host.ScalarAsync<long>($"SELECT count(*) FROM admin.admin_recovery_codes WHERE admin_id = '{other}'"));
    }

    [Fact]
    public async Task Reset_password_sets_the_password_clears_the_lockout_and_renews_the_stamp()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET access_failed_count = 5, lockout_end = now() + interval '1 hour' RETURNING 1) SELECT count(*)::int FROM u");
        var stamp = await host.ScalarAsync<string>("SELECT security_stamp FROM admin.admins");

        var result = await host.RunAsync(TestInput.Environment(AdminAccountCommands.ResetPasswordVariable, NewPassword), "reset-password", "--email", Email);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckPasswordAsync(Email, NewPassword, default)).Outcome);
        Assert.Equal(CredentialOutcome.Failed, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).Outcome);
        Assert.NotEqual(stamp, await host.ScalarAsync<string>("SELECT security_stamp FROM admin.admins"));
    }

    [Fact]
    public async Task Reset_password_refuses_a_password_equal_to_the_email()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        var before = await Row(host);

        var result = await host.RunAsync(TestInput.Environment(AdminAccountCommands.ResetPasswordVariable, Email), "reset-password", "--email", Email);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(before, await Row(host));
    }

    [Fact]
    public async Task Account_commands_write_their_audit_entries()
    {
        var hook = new RecordingAuditHook();
        var db = await postgres.CreateDatabaseAsync();
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db), s => s.AddSingleton<IAdminAuthAuditHook>(hook));
        Assert.Equal(0, (await AdminKitHosts.RunAsync(host, TestInput.None, "admin-kit", "migrate")).ExitCode);

        Assert.Equal(0, (await AdminKitHosts.RunAsync(host, TestInput.None, "admin-kit", "setup-token")).ExitCode);
        var input = TestInput.Environment(AdminAccountCommands.SuperAdminPasswordVariable, AccountsHost.Password);
        Assert.Equal(0, (await AdminKitHosts.RunAsync(host, input, "admin-kit", "create-superadmin", "--email", Email)).ExitCode);
        Assert.Equal(0, (await AdminKitHosts.RunAsync(host, TestInput.None, "admin-kit", "unlock", "--email", Email)).ExitCode);
        Assert.Equal(0, (await AdminKitHosts.RunAsync(host, TestInput.None, "admin-kit", "reset-mfa", "--email", Email)).ExitCode);
        var reset = TestInput.Environment(AdminAccountCommands.ResetPasswordVariable, NewPassword);
        Assert.Equal(0, (await AdminKitHosts.RunAsync(host, reset, "admin-kit", "reset-password", "--email", Email)).ExitCode);

        Assert.Equal(
            ["setup.token.create", "admins.create", "admins.unlock", "admins.mfa.reset", "admins.password.reset"],
            hook.Entries.Select(e => e.Action));
        Assert.All(hook.Entries, e => Assert.Equal(AdminActor.System("cli"), e.Actor));
        Assert.Equal("source=cli", hook.Entries[1].Reason);
        Assert.All(hook.Entries, e => Assert.DoesNotContain(AccountsHost.Password, e.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Host_executable_reads_the_password_from_redirected_standard_input()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);

        var (code, output, error) = await RunTestHostAsync(db, AccountsHost.Password + "\n", "admin-kit", "create-superadmin", "--email", Email);

        Assert.True(code == 0, error);
        Assert.DoesNotContain(AccountsHost.Password, output + error, StringComparison.Ordinal);
        Assert.Equal(1L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.admins"));
    }

    private static Task<string> Row(AccountsHost host) =>
        host.ScalarAsync<string>("SELECT concat_ws('|', password_hash, security_stamp, version, access_failed_count) FROM admin.admins ORDER BY created_at LIMIT 1");

    private static string Token(string output) => output.Split('\n', StringSplitOptions.TrimEntries)[1];

    private static async Task<(int ExitCode, string Output, string Error)> RunTestHostAsync(string connectionString, string standardInput, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "AdminKit.TestHost.dll"));
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["ConnectionStrings__AdminKit"] = connectionString;
        start.Environment["DOTNET_ENVIRONMENT"] = "Testing";
        start.Environment.Remove(AdminAccountCommands.SuperAdminPasswordVariable);
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(standardInput);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output, await error);
    }

    private sealed class RecordingAuditHook : IAdminAuthAuditHook
    {
        public List<AdminAuthAuditEntry> Entries { get; } = [];

        public Task WriteAsync(AdminAuthAuditEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
