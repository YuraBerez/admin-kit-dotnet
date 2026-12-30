using AdminKit.Auth;
using AdminKit.Data;
using AdminKit.Mcp.Tokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Mcp.Tests;

/// <summary>
/// The fresh proof of a token issue: a current TOTP code for an admin with MFA enrolled, else the password. The
/// proof shares the attempt counter and the lockout of the sign-in, a TOTP time step is accepted once, and the
/// proof is never stored, logged or audited.
/// </summary>
public sealed class TokenProofTests
{
    private const string WrongPassword = "wrong horse battery staple 4417";

    [Fact]
    public async Task A_correct_TOTP_code_issues_a_token_with_proof_totp_in_the_audit_entry()
    {
        var (host, _, admin, secret) = await MfaAdminAsync();
        await using var __ = host;

        var issued = await TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Code(host.Services, secret));

        Assert.StartsWith("akmcp_", issued.Token, StringComparison.Ordinal);
        var entry = Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.CreateAction));
        Assert.Equal("succeeded", entry.Outcome);
        Assert.Contains("\"Proof\":\"totp\"", entry.After, StringComparison.Ordinal);
        Assert.Equal(0, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
    }

    [Fact]
    public async Task A_correct_password_of_an_admin_without_MFA_issues_a_token_with_proof_pwd()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        await using (var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, admin)))
        {
            Assert.Equal(McpProofKind.Password, await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().ProofKindAsync(default));
        }

        await TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Password);

        var entry = Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.CreateAction));
        Assert.Contains("\"Proof\":\"pwd\"", entry.After, StringComparison.Ordinal);
        Assert.Single(await TokenWorld.AuditAsync(host.Services, AdminCredentialService.ReauthAction), e => e.Outcome == "succeeded");
    }

    [Fact]
    public async Task The_proof_kind_of_an_admin_with_MFA_is_totp()
    {
        var (host, _, admin, _) = await MfaAdminAsync();
        await using var __ = host;
        await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, admin));

        Assert.Equal(McpProofKind.Totp, await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().ProofKindAsync(default));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task No_proof_gets_proof_required_with_no_row_no_counted_attempt_and_a_failed_audit_entry(string? proof)
    {
        var (host, _, admin, _) = await MfaAdminAsync();
        await using var __ = host;

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: proof));

        Assert.Equal(McpTokenException.ProofRequired, error.Code);
        await AssertNoTokenAsync(host);
        Assert.Equal(0, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
        var entry = Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.CreateAction));
        Assert.Equal("failed", entry.Outcome);
        Assert.Equal(McpTokenException.ProofRequired, entry.Reason);
    }

    [Fact]
    public async Task A_wrong_code_gets_proof_failed_counts_one_attempt_and_writes_a_failed_audit_entry()
    {
        var (host, _, admin, secret) = await MfaAdminAsync();
        await using var __ = host;

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Code(host.Services, secret, steps: 5)));

        Assert.Equal(McpTokenException.ProofFailed, error.Code);
        await AssertNoTokenAsync(host);
        Assert.Equal(1, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
        Assert.Equal(McpTokenException.ProofFailed, Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.CreateAction)).Reason);
        Assert.Contains(await TokenWorld.AuditAsync(host.Services, "auth.mfa"), e => e.Outcome == "failed" && e.Reason == "totp");
    }

    [Fact]
    public async Task A_wrong_password_gets_proof_failed_and_counts_one_attempt()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: WrongPassword));

        Assert.Equal(McpTokenException.ProofFailed, error.Code);
        await AssertNoTokenAsync(host);
        Assert.Equal(1, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
        Assert.Contains(await TokenWorld.AuditAsync(host.Services, AdminCredentialService.ReauthAction), e => e.Outcome == "failed" && e.Reason == "password");
    }

    [Fact]
    public async Task An_admin_with_MFA_who_sends_the_password_gets_proof_failed()
    {
        var (host, _, admin, _) = await MfaAdminAsync();
        await using var __ = host;

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Password));

        Assert.Equal(McpTokenException.ProofFailed, error.Code);
        await AssertNoTokenAsync(host);
    }

    [Fact]
    public async Task Six_correct_password_issues_never_lock_the_admin_out()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        for (var i = 0; i < 6; i++)
        {
            await TokenWorld.IssueAsync(host.Services, admin, name: $"Agent {i}");
        }

        var row = await TokenWorld.RowAsync(host.Services, admin);
        Assert.Equal(0, row.AccessFailedCount);
        Assert.Null(row.LockoutEnd);
    }

    [Fact]
    public async Task Max_failed_codes_lock_the_admin_out_then_the_correct_code_also_gets_locked_out_until_the_lockout_ends()
    {
        var (host, time, admin, secret) = await MfaAdminAsync();
        await using var __ = host;
        var signIn = host.Services.GetRequiredService<IOptions<AdminKitOptions>>().Value.SignIn;

        for (var i = 0; i < signIn.MaxFailedAttempts; i++)
        {
            var failed = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Code(host.Services, secret, steps: 5)));
            Assert.Equal(McpTokenException.ProofFailed, failed.Code);
        }

        var locked = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Code(host.Services, secret)));
        Assert.Equal(McpTokenException.LockedOut, locked.Code);
        await AssertNoTokenAsync(host);

        time.Advance(signIn.LockoutDuration + TimeSpan.FromSeconds(1));
        await TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Code(host.Services, secret));
        Assert.Equal(0, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
    }

    [Fact]
    public async Task Failed_sign_ins_and_failed_proofs_share_one_counter()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var credentials = host.Services.GetRequiredService<AdminCredentialService>();
        var max = host.Services.GetRequiredService<IOptions<AdminKitOptions>>().Value.SignIn.MaxFailedAttempts;

        for (var i = 0; i < max - 1; i++)
        {
            Assert.Equal(CredentialOutcome.Failed, (await credentials.CheckPasswordAsync("ada@example.com", WrongPassword, default)).Outcome);
        }

        await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: WrongPassword));
        var locked = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin));

        Assert.Equal(McpTokenException.LockedOut, locked.Code);
        Assert.Equal(CredentialOutcome.LockedOut, (await credentials.CheckPasswordAsync("ada@example.com", TokenWorld.Password, default)).Outcome);
    }

    [Fact]
    public async Task A_code_already_used_by_a_step_up_gets_proof_replay()
    {
        var (host, _, admin, secret) = await MfaAdminAsync();
        await using var __ = host;
        var code = TokenWorld.Code(host.Services, secret);
        Assert.Equal(CredentialOutcome.Succeeded, (await host.Services.GetRequiredService<AdminCredentialService>().CheckTotpAsync(admin, code, null, default)).Outcome);

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: code));

        Assert.Equal(McpTokenException.ProofReplay, error.Code);
        await AssertNoTokenAsync(host);
    }

    [Fact]
    public async Task One_code_for_two_issues_gives_one_token_and_the_next_step_gives_the_second()
    {
        var (host, time, admin, secret) = await MfaAdminAsync();
        await using var __ = host;
        var code = TokenWorld.Code(host.Services, secret);

        await TokenWorld.IssueAsync(host.Services, admin, proof: code);
        var again = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: code));
        time.Advance(AdminTotp.Period);
        await TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Code(host.Services, secret));

        Assert.Equal(McpTokenException.ProofReplay, again.Code);
        await using var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        Assert.Equal(2, await db.McpTokens.CountAsync());
    }

    [Fact]
    public async Task Two_parallel_issues_with_one_code_give_one_token()
    {
        var (host, _, admin, secret) = await MfaAdminAsync();
        await using var __ = host;
        var code = TokenWorld.Code(host.Services, secret);

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            try
            {
                await TokenWorld.IssueAsync(host.Services, admin, proof: code);
                return "ok";
            }
            catch (McpTokenException ex)
            {
                return ex.Code;
            }
        })));

        Assert.Equal(["ok", McpTokenException.ProofReplay], results.Order(StringComparer.Ordinal));
        await using var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        Assert.Equal(1, await db.McpTokens.CountAsync());
    }

    [Fact]
    public async Task A_full_token_list_gets_too_many_tokens_before_the_proof_so_the_code_and_the_attempt_stay()
    {
        var (host, time, admin, secret) = await MfaAdminAsync();
        await using var __ = host;
        var issued = new List<McpTokenIssued>();
        for (var i = 0; i < McpTokenService.MaxActiveTokens; i++)
        {
            issued.Add(await TokenWorld.IssueAsync(host.Services, admin, name: $"Agent {i}", proof: TokenWorld.Code(host.Services, secret)));
            time.Advance(AdminTotp.Period);
        }

        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.AccessFailedCount, 2), ct));
        var lastStep = (await TokenWorld.RowAsync(host.Services, admin)).TotpLastTimeStep;
        var code = TokenWorld.Code(host.Services, secret);

        var full = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: code));

        Assert.Equal(McpTokenException.TooManyTokens, full.Code);
        var row = await TokenWorld.RowAsync(host.Services, admin);
        Assert.Equal(2, row.AccessFailedCount);
        Assert.Equal(lastStep, row.TotpLastTimeStep);

        // The admin revokes one token and retries with the same code: it was not spent, so no proof_replay.
        await using (var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, admin)))
        {
            await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().RevokeAsync(issued[0].Id, default);
        }

        await TokenWorld.IssueAsync(host.Services, admin, proof: code);
        Assert.Equal(0, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
    }

    [Fact]
    public async Task A_read_write_token_from_a_session_without_MFA_gets_mfa_required_before_the_proof()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, mfa: false, readOnly: false));
        Assert.Equal(0, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
        var readOnly = await TokenWorld.IssueAsync(host.Services, admin, mfa: false, readOnly: true);

        Assert.Equal(McpTokenException.MfaRequired, error.Code);
        Assert.True(readOnly.ReadOnly);
        Assert.Contains(await TokenWorld.AuditAsync(host.Services, McpTokenService.CreateAction), e => e.Outcome == "failed" && e.Reason == McpTokenException.MfaRequired);
    }

    [Fact]
    public async Task A_revoked_session_gets_session_ended_and_a_wrong_proof_counts_no_attempt()
    {
        var (host, _, admin, secret) = await MfaAdminAsync();
        await using var __ = host;
        var stolen = await TokenWorld.CookieAsync(host.Services, admin);
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.SecurityStamp, "after-sign-out-everywhere"), ct));
        await using var scope = TokenWorld.Scope(host.Services, stolen);
        var service = scope.ServiceProvider.GetRequiredService<IMcpTokenService>();

        for (var i = 0; i < 10; i++)
        {
            var error = await Assert.ThrowsAsync<McpTokenException>(() => service.IssueAsync(new McpTokenRequest("Agent", McpTokenLifetime.OneDay), TokenWorld.Code(host.Services, secret, steps: 5), default));
            Assert.Equal(McpTokenException.SessionEnded, error.Code);
        }

        var row = await TokenWorld.RowAsync(host.Services, admin);
        Assert.Equal(0, row.AccessFailedCount);
        Assert.Null(row.LockoutEnd);
    }

    [Fact]
    public async Task An_admin_without_use_gets_forbidden_before_the_proof_and_counts_no_attempt()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", []);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: WrongPassword));

        Assert.Equal(0, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
    }

    [Fact]
    public async Task An_unreadable_TOTP_secret_gets_proof_unavailable()
    {
        var (host, _, admin, secret) = await MfaAdminAsync();
        await using var __ = host;
        var garbage = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 };
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.TotpSecret, garbage), ct));

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, proof: TokenWorld.Code(host.Services, secret)));

        Assert.Equal(McpTokenException.ProofUnavailable, error.Code);
        Assert.Equal(McpTokenException.ProofUnavailable, Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.CreateAction)).Reason);
    }

    [Fact]
    public async Task No_audit_entry_log_entry_or_exception_text_has_the_password_or_the_code()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, minimumLevel: Microsoft.Extensions.Logging.LogLevel.Trace);
        var pwdAdmin = await TokenWorld.AdminAsync(host.Services, "pwd@example.com", [McpPermissions.Use]);
        var mfaAdmin = await TokenWorld.AdminAsync(host.Services, "mfa@example.com", [McpPermissions.Use]);
        var secret = await TokenWorld.EnableTotpAsync(host.Services, mfaAdmin);
        var code = TokenWorld.Code(host.Services, secret);
        var wrongCode = TokenWorld.Code(host.Services, secret, steps: 7);
        var texts = new List<string>();

        await TokenWorld.IssueAsync(host.Services, pwdAdmin, proof: TokenWorld.Password);
        texts.Add((await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, pwdAdmin, proof: WrongPassword))).ToString());
        await TokenWorld.IssueAsync(host.Services, mfaAdmin, proof: code);
        texts.Add((await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, mfaAdmin, proof: code))).ToString());
        texts.Add((await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, mfaAdmin, proof: wrongCode))).ToString());
        texts.Add(new McpTokenRequest("Agent", McpTokenLifetime.OneDay).ToString());

        await using (var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync())
        {
            foreach (var e in await db.AuditEntries.AsNoTracking().ToListAsync())
            {
                texts.Add(string.Join('|', e.Action, e.Reason, e.Before, e.After, e.TargetId, e.ActorName));
            }
        }

        texts.AddRange(host.Logs.Entries.Select(e => e.Message));
        Assert.NotEmpty(host.Logs.Entries);
        foreach (var secretText in new[] { TokenWorld.Password, WrongPassword, code, wrongCode })
        {
            Assert.DoesNotContain(texts, t => t?.Contains(secretText, StringComparison.Ordinal) == true);
        }
    }

    private static async Task<(McpHost Host, ManualTime Time, Guid Admin, byte[] Secret)> MfaAdminAsync()
    {
        var time = new ManualTime(TokenWorld.Start);
        var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var secret = await TokenWorld.EnableTotpAsync(host.Services, admin);
        return (host, time, admin, secret);
    }

    private static async Task AssertNoTokenAsync(McpHost host)
    {
        await using var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        Assert.Equal(0, await db.McpTokens.CountAsync());
    }
}
