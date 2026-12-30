using AdminKit.Auth;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Accounts;

public sealed class CredentialTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Email = "owner@example.com";
    private const string WrongPassword = "wrong horse battery staple";

    [Fact]
    public async Task Correct_password_succeeds_and_does_not_reset_the_counter()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);

        var result = await host.Credentials.CheckPasswordAsync("  OWNER@example.com ", AccountsHost.Password, default);

        Assert.Equal(CredentialOutcome.Succeeded, result.Outcome);
        Assert.Equal(id, result.AdminId);
        Assert.False(result.MfaEnabled);
        Assert.Equal(await Stamp(host, id), result.SecurityStamp);
        Assert.Equal(2, await host.ScalarAsync<int>("SELECT access_failed_count FROM admin.admins"));
    }

    [Fact]
    public async Task Every_failure_runs_the_hasher_exactly_once()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        await host.CreateAdminAsync("inactive@example.com");
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET is_active = false WHERE email = 'inactive@example.com' RETURNING 1) SELECT count(*)::int FROM u");
        await host.CreateAdminAsync("locked@example.com");
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET lockout_end = now() + interval '1 day' WHERE email = 'locked@example.com' RETURNING 1) SELECT count(*)::int FROM u");

        (string Email, string Password, CredentialOutcome Outcome)[] cases =
        [
            (Email, WrongPassword, CredentialOutcome.Failed),
            ("unknown@example.com", AccountsHost.Password, CredentialOutcome.Failed),
            ("inactive@example.com", AccountsHost.Password, CredentialOutcome.Inactive),
            ("locked@example.com", AccountsHost.Password, CredentialOutcome.LockedOut),
        ];
        foreach (var (email, password, outcome) in cases)
        {
            host.Hasher.Reset();

            var result = await host.Credentials.CheckPasswordAsync(email, password, default);

            Assert.Equal(outcome, result.Outcome);
            Assert.Null(result.AdminId);
            Assert.Equal(1, host.Hasher.AllVerifies);
        }
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_until_the_lockout_ends()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(CredentialOutcome.Failed, (await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default)).Outcome);
        }

        Assert.Equal(CredentialOutcome.LockedOut, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).Outcome);
        host.Time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(CredentialOutcome.LockedOut, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).Outcome);
        host.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).Outcome);

        // An expired lockout starts a new count at 1.
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT access_failed_count FROM admin.admins"));
    }

    [Fact]
    public async Task Failures_during_a_lockout_do_not_extend_it()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        for (var i = 0; i < 5; i++)
        {
            await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);
        }

        var lockoutEnd = await host.ScalarAsync<DateTime>("SELECT lockout_end FROM admin.admins");
        host.Time.Advance(TimeSpan.FromMinutes(10));
        await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);

        Assert.Equal(lockoutEnd, await host.ScalarAsync<DateTime>("SELECT lockout_end FROM admin.admins"));
    }

    [Fact]
    public async Task Unlock_command_clears_the_lockout_early()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        for (var i = 0; i < 5; i++)
        {
            await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);
        }

        Assert.Equal(0, (await host.RunAsync(TestInput.None, "unlock", "--email", Email)).ExitCode);

        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).Outcome);
    }

    [Fact]
    public async Task Password_and_TOTP_failures_share_one_counter()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        for (var i = 0; i < 3; i++)
        {
            await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);
        }

        await host.Credentials.CheckTotpAsync(id, "000000", null, default);
        await host.Credentials.CheckTotpAsync(id, "000001", null, default);

        Assert.Equal(CredentialOutcome.LockedOut, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), null, default)).Outcome);
    }

    [Fact]
    public async Task A_known_password_after_four_wrong_codes_does_not_reset_the_counter()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        for (var i = 0; i < 4; i++)
        {
            await host.Credentials.CheckTotpAsync(id, "000000", null, default);
        }

        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).Outcome);

        // The password attempt counted too: the account is locked now.
        Assert.Equal(CredentialOutcome.LockedOut, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), null, default)).Outcome);
    }

    [Fact]
    public async Task Parallel_burst_of_wrong_passwords_runs_at_most_five_real_checks()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        host.Hasher.Reset();

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => host.Credentials.CheckPasswordAsync(Email, WrongPassword, default))));

        Assert.Equal(5, host.Hasher.RealVerifies);
        Assert.Equal(50, host.Hasher.AllVerifies);
        Assert.Equal(5, results.Count(r => r.Outcome == CredentialOutcome.Failed));
        Assert.Equal(45, results.Count(r => r.Outcome == CredentialOutcome.LockedOut));
        Assert.True(await host.ScalarAsync<bool>("SELECT lockout_end IS NOT NULL FROM admin.admins"));
    }

    [Fact]
    public async Task Parallel_burst_of_wrong_TOTP_codes_runs_at_most_five_checks()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var nonce = await host.StartPendingSignInAsync(id);
        var valid = host.CodeAt(secret);
        var wrong = Enumerable.Range(0, 50).Select(i => (100_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture)).Where(c => c != valid).Take(50);

        var results = await Task.WhenAll(wrong.Select(code => Task.Run(() => host.Credentials.CheckTotpAsync(id, code, nonce, default))));

        Assert.True(host.Totp.Verifies <= 5, $"{host.Totp.Verifies} TOTP checks ran");
        Assert.Equal(results.Length - host.Totp.Verifies, results.Count(r => r.Outcome == CredentialOutcome.LockedOut));
        Assert.Equal(CredentialOutcome.LockedOut, (await host.Credentials.CheckTotpAsync(id, valid, nonce, default)).Outcome);
    }

    [Fact]
    public async Task Parallel_burst_of_wrong_recovery_codes_checks_at_most_five()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var codes = await host.AddRecoveryCodesAsync(id);
        var wrong = Enumerable.Range(0, 50).Select(_ => AdminSecrets.CreateRecoveryCode()).ToList();

        var results = await Task.WhenAll(wrong.Select(code => Task.Run(() => host.Credentials.CheckRecoveryCodeAsync(id, code, null, default))));

        Assert.Equal(5, results.Count(r => r.Outcome == CredentialOutcome.Failed));
        Assert.Equal(45, results.Count(r => r.Outcome == CredentialOutcome.LockedOut));
        Assert.Equal(CredentialOutcome.LockedOut, (await host.Credentials.CheckRecoveryCodeAsync(id, codes[0], null, default)).Outcome);
        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_recovery_codes WHERE used_at IS NOT NULL"));
    }

    [Fact]
    public async Task TOTP_success_resets_the_counter_and_a_replay_is_refused()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        await host.Credentials.CheckTotpAsync(id, "000000", null, default);
        var code = host.CodeAt(secret);

        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckTotpAsync(id, code, null, default)).Outcome);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT access_failed_count FROM admin.admins"));
        Assert.Equal(CredentialOutcome.Replay, (await host.Credentials.CheckTotpAsync(id, code, null, default)).Outcome);
        Assert.Equal(AdminTotp.GetTimeStep(host.Time.GetUtcNow()), await host.ScalarAsync<long>("SELECT totp_last_time_step FROM admin.admins"));
    }

    [Fact]
    public async Task Code_with_spaces_is_accepted()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var code = host.CodeAt(secret);

        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckTotpAsync(id, $" {code[..3]} {code[3..]} ", null, default)).Outcome);
    }

    [Fact]
    public async Task One_code_posted_twice_in_parallel_succeeds_once()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var code = host.CodeAt(secret);

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => host.Credentials.CheckTotpAsync(id, code, null, default))));

        Assert.Equal(1, results.Count(r => r.Outcome == CredentialOutcome.Succeeded));
        Assert.Equal(1, results.Count(r => r.Outcome == CredentialOutcome.Replay));
    }

    [Fact]
    public async Task An_older_step_after_a_newer_one_is_refused()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var newer = host.CodeAt(secret, TimeSpan.FromSeconds(30));
        var older = host.CodeAt(secret);

        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckTotpAsync(id, newer, null, default)).Outcome);
        Assert.Equal(CredentialOutcome.Replay, (await host.Credentials.CheckTotpAsync(id, older, null, default)).Outcome);
    }

    [Fact]
    public async Task Pending_sign_in_completes_once_and_clears_the_nonce()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var nonce = await host.StartPendingSignInAsync(id);

        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), nonce, default)).Outcome);
        Assert.True(await host.ScalarAsync<bool>("SELECT pending_sign_in_hash IS NULL AND pending_sign_in_step IS NULL AND last_sign_in_at IS NOT NULL FROM admin.admins"));

        // The same pending cookie with the next code: the nonce was used.
        host.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(CredentialOutcome.Replay, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), nonce, default)).Outcome);
    }

    [Fact]
    public async Task Only_the_latest_pending_sign_in_completes()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var first = await host.StartPendingSignInAsync(id);
        var second = await host.StartPendingSignInAsync(id);

        Assert.Equal(CredentialOutcome.Replay, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), first, default)).Outcome);
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), second, default)).Outcome);
    }

    [Fact]
    public async Task A_check_without_a_nonce_keeps_a_pending_sign_in_valid()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var nonce = await host.StartPendingSignInAsync(id);

        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), null, default)).Outcome);
        Assert.Equal(CredentialOutcome.Replay, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), null, default)).Outcome);
        host.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), nonce, default)).Outcome);
    }

    [Fact]
    public async Task Recovery_code_is_single_use()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var codes = await host.AddRecoveryCodesAsync(id);
        await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);

        var first = await host.Credentials.CheckRecoveryCodeAsync(id, codes[0].ToLowerInvariant().Replace('-', ' '), null, default);
        var second = await host.Credentials.CheckRecoveryCodeAsync(id, codes[0], null, default);

        Assert.Equal(new CodeCheckResult(CredentialOutcome.Succeeded, 9), first);
        Assert.Equal(CredentialOutcome.Failed, second.Outcome);
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT access_failed_count FROM admin.admins"));
    }

    [Fact]
    public async Task One_recovery_code_posted_twice_in_parallel_succeeds_once()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var codes = await host.AddRecoveryCodesAsync(id);

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => host.Credentials.CheckRecoveryCodeAsync(id, codes[3], null, default))));

        Assert.Equal(1, results.Count(r => r.Outcome == CredentialOutcome.Succeeded));
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_recovery_codes WHERE used_at IS NOT NULL"));
    }

    [Fact]
    public async Task Recovery_code_with_a_used_nonce_stays_unused()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var codes = await host.AddRecoveryCodesAsync(id);
        var used = await host.StartPendingSignInAsync(id);
        var latest = await host.StartPendingSignInAsync(id);

        Assert.Equal(CredentialOutcome.Replay, (await host.Credentials.CheckRecoveryCodeAsync(id, codes[0], used, default)).Outcome);
        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_recovery_codes WHERE used_at IS NOT NULL"));
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckRecoveryCodeAsync(id, codes[0], latest, default)).Outcome);
        Assert.True(await host.ScalarAsync<bool>("SELECT pending_sign_in_hash IS NULL FROM admin.admins"));
    }

    [Fact]
    public async Task Unreadable_TOTP_secret_is_a_result_not_an_exception()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        await host.SetUnreadableTotpSecretAsync(id);
        var codes = await host.AddRecoveryCodesAsync(id);

        Assert.Equal(CredentialOutcome.SecretUnreadable, (await host.Credentials.CheckTotpAsync(id, "123456", null, default)).Outcome);
        Assert.Equal(0, host.Totp.Verifies);
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckRecoveryCodeAsync(id, codes[0], null, default)).Outcome);
    }

    [Fact]
    public async Task Inactive_admin_cannot_use_a_code()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(id);
        var codes = await host.AddRecoveryCodesAsync(id);
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET is_active = false RETURNING 1) SELECT count(*)::int FROM u");

        Assert.Equal(CredentialOutcome.Inactive, (await host.Credentials.CheckTotpAsync(id, host.CodeAt(secret), null, default)).Outcome);
        Assert.Equal(CredentialOutcome.Inactive, (await host.Credentials.CheckRecoveryCodeAsync(id, codes[0], null, default)).Outcome);
    }

    [Fact]
    public async Task Old_hash_is_replaced_at_sign_in()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var oldHash = new PasswordHasher<object>().HashPassword(new object(), AccountsHost.Password);
        await host.ScalarAsync<int>($"WITH u AS (UPDATE admin.admins SET password_hash = '{oldHash}' RETURNING 1) SELECT count(*)::int FROM u");

        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).Outcome);

        var newHash = await host.ScalarAsync<string>("SELECT password_hash FROM admin.admins");
        Assert.NotEqual(oldHash, newHash);
        Assert.Equal(PasswordVerificationResult.Success, new AdminPasswordHasher().Verify(newHash, AccountsHost.Password));
        Assert.Equal(id, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).AdminId);
    }

    [Fact]
    public async Task Checks_inside_an_open_unit_of_work_throw_and_count_nothing()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var unit = host.Host.Services.GetRequiredService<IAdminUnitOfWork>();
        host.Hasher.Reset();

        await Assert.ThrowsAsync<InvalidOperationException>(() => unit.ExecuteAsync(ct => host.Credentials.CheckPasswordAsync(Email, WrongPassword, ct)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => unit.ExecuteAsync(ct => host.Credentials.CheckTotpAsync(id, "123456", null, ct)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => unit.ExecuteAsync(ct => host.Credentials.CheckRecoveryCodeAsync(id, "ABCD-EFGH-IJKL-MNOP", null, ct)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => unit.ExecuteAsync(ct => host.Credentials.ReserveAsync(id, ct)));

        Assert.Equal(0, host.Hasher.AllVerifies);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT access_failed_count FROM admin.admins"));
    }

    [Fact]
    public async Task Checks_outside_a_unit_count_the_attempt_even_when_the_caller_fails_later()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        await host.CreateAdminAsync();
        var unit = host.Host.Services.GetRequiredService<IAdminUnitOfWork>();

        var result = await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);
        await Assert.ThrowsAsync<TimeoutException>(() => unit.ExecuteAsync<int>(_ => throw new TimeoutException("caller fails after the check")));

        Assert.Equal(CredentialOutcome.Failed, result.Outcome);
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT access_failed_count FROM admin.admins"));
    }

    [Fact]
    public async Task A_password_re_check_by_ID_resets_the_counter_on_success_and_audits_auth_reauth()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);

        var results = new List<PasswordCheckResult>();
        for (var i = 0; i < 6; i++)
        {
            results.Add(await host.Credentials.CheckPasswordAsync(id, AccountsHost.Password, AdminCredentialService.ReauthAction, default));
        }

        Assert.All(results, r => Assert.Equal(CredentialOutcome.Succeeded, r.Outcome));
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT access_failed_count FROM admin.admins"));
        Assert.Equal(6L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.audit_entries WHERE action = 'auth.reauth' AND outcome = 'succeeded'"));
        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.audit_entries WHERE action = 'auth.sign_in' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task A_password_re_check_by_ID_runs_the_hasher_once_for_every_outcome()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var mfa = await host.CreateAdminAsync("mfa@example.com");
        await host.EnableTotpAsync(mfa);
        var inactive = await host.CreateAdminAsync("inactive@example.com");
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET is_active = false WHERE email = 'inactive@example.com' RETURNING 1) SELECT count(*)::int FROM u");
        var locked = await host.CreateAdminAsync("locked@example.com");
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET lockout_end = now() + interval '1 day' WHERE email = 'locked@example.com' RETURNING 1) SELECT count(*)::int FROM u");

        (Guid Id, string Password, CredentialOutcome Outcome, string Reason)[] cases =
        [
            (id, WrongPassword, CredentialOutcome.Failed, "password"),
            (mfa, AccountsHost.Password, CredentialOutcome.Failed, "mfa_enabled"),
            (inactive, AccountsHost.Password, CredentialOutcome.Inactive, "inactive"),
            (locked, AccountsHost.Password, CredentialOutcome.LockedOut, "locked_out"),
            (id, AccountsHost.Password, CredentialOutcome.Succeeded, "password"),
        ];
        foreach (var (admin, password, outcome, reason) in cases)
        {
            host.Hasher.Reset();

            var result = await host.Credentials.CheckPasswordAsync(admin, password, AdminCredentialService.ReauthAction, default);

            Assert.Equal(outcome, result.Outcome);
            Assert.Equal(1, host.Hasher.AllVerifies);
            var expected = outcome == CredentialOutcome.Succeeded ? "succeeded" : "failed";
            Assert.True(
                await host.ScalarAsync<long>($"SELECT count(*) FROM admin.audit_entries WHERE action = 'auth.reauth' AND outcome = '{expected}' AND reason = '{reason}' AND target_id = '{admin}'") >= 1,
                $"no auth.reauth {expected} {reason} entry");
        }

        // The MFA admin's password is right, but it is no proof: the attempt still counts.
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT access_failed_count FROM admin.admins WHERE id = '{mfa}'"));
    }

    [Fact]
    public async Task Password_re_checks_by_ID_share_the_lockout_with_the_sign_in()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        for (var i = 0; i < 3; i++)
        {
            await host.Credentials.CheckPasswordAsync(Email, WrongPassword, default);
        }

        await host.Credentials.CheckPasswordAsync(id, WrongPassword, AdminCredentialService.ReauthAction, default);
        await host.Credentials.CheckPasswordAsync(id, WrongPassword, AdminCredentialService.ReauthAction, default);

        Assert.Equal(CredentialOutcome.LockedOut, (await host.Credentials.CheckPasswordAsync(id, AccountsHost.Password, AdminCredentialService.ReauthAction, default)).Outcome);
        Assert.Equal(CredentialOutcome.LockedOut, (await host.Credentials.CheckPasswordAsync(Email, AccountsHost.Password, default)).Outcome);
        host.Time.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckPasswordAsync(id, AccountsHost.Password, AdminCredentialService.ReauthAction, default)).Outcome);
    }

    [Fact]
    public async Task A_password_re_check_by_ID_replaces_an_old_hash_and_throws_inside_a_unit()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var oldHash = new PasswordHasher<object>().HashPassword(new object(), AccountsHost.Password);
        await host.ScalarAsync<int>($"WITH u AS (UPDATE admin.admins SET password_hash = '{oldHash}' RETURNING 1) SELECT count(*)::int FROM u");
        var unit = host.Host.Services.GetRequiredService<IAdminUnitOfWork>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => unit.ExecuteAsync(ct => host.Credentials.CheckPasswordAsync(id, AccountsHost.Password, AdminCredentialService.ReauthAction, ct)));
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Credentials.CheckPasswordAsync(id, AccountsHost.Password, AdminCredentialService.ReauthAction, default)).Outcome);

        var newHash = await host.ScalarAsync<string>("SELECT password_hash FROM admin.admins");
        Assert.NotEqual(oldHash, newHash);
        Assert.Equal(PasswordVerificationResult.Success, new AdminPasswordHasher().Verify(newHash, AccountsHost.Password));
    }

    private static Task<string> Stamp(AccountsHost host, Guid id) => host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{id}'");
}
