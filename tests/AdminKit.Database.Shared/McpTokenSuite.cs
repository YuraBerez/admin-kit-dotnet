using System.Net;
using System.Security.Cryptography;
using AdminKit.Data;
using AdminKit.Mcp;
using AdminKit.Mcp.Tokens;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Database.Tests;

/// <summary>
/// The table <c>mcp_tokens</c> on one provider: every column, the unique hash and the cascade delete; and the
/// token flow of AdminKit.Mcp (issue, the byte hash lookup, the conditional last-use write, revoke, cleanup, and
/// the 10-token limit under parallel issues); and the proof of an issue on the provider (the TOTP time step that
/// a conditional write accepts once, also for two parallel issues, and the lockout counter that the proof shares).
/// </summary>
public abstract class McpTokenSuite(IAdminDatabase database)
{
    private static readonly DateTimeOffset Created = new(2026, 12, 29, 10, 15, 30, TimeSpan.Zero);

    [Fact]
    public async Task A_token_row_keeps_every_column()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var row = Token(admin);
        row.MfaUntil = Created.AddHours(8);
        row.LastUsedAt = Created.AddMinutes(5);
        row.LastUsedIp = "203.0.113.0";
        row.RevokedAt = Created.AddDays(1);
        row.RevokedBy = admin.ToString();

        await host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.Add(row);
            return await c.SaveChangesAsync(ct);
        });

        await using var context = await host.ContextAsync();
        var read = await context.McpTokens.AsNoTracking().SingleAsync(t => t.Id == row.Id);
        Assert.Equal(admin, read.AdminId);
        Assert.Equal(row.Name, read.Name);
        Assert.Equal(row.TokenHash, read.TokenHash);
        Assert.Equal(row.Prefix, read.Prefix);
        Assert.Equal(row.TokenStamp, read.TokenStamp);
        Assert.True(read.ReadOnly);
        Assert.Equal(row.MfaUntil, read.MfaUntil);
        Assert.Equal(row.CreatedAt, read.CreatedAt);
        Assert.Equal(row.ExpiresAt, read.ExpiresAt);
        Assert.Equal(row.LastUsedAt, read.LastUsedAt);
        Assert.Equal(row.LastUsedIp, read.LastUsedIp);
        Assert.Equal(row.RevokedAt, read.RevokedAt);
        Assert.Equal(row.RevokedBy, read.RevokedBy);
    }

    [Fact]
    public async Task The_nullable_columns_take_null()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var row = Token(admin);
        row.ReadOnly = false;

        await host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.Add(row);
            return await c.SaveChangesAsync(ct);
        });

        await using var context = await host.ContextAsync();
        var read = await context.McpTokens.AsNoTracking().SingleAsync();
        Assert.False(read.ReadOnly);
        Assert.Null(read.MfaUntil);
        Assert.Null(read.LastUsedAt);
        Assert.Null(read.LastUsedIp);
        Assert.Null(read.RevokedAt);
        Assert.Null(read.RevokedBy);
    }

    [Fact]
    public async Task A_duplicate_token_hash_is_refused()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var first = Token(admin);
        var second = Token(admin);
        second.TokenHash = first.TokenHash;
        await host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.Add(first);
            return await c.SaveChangesAsync(ct);
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.Add(second);
            return await c.SaveChangesAsync(ct);
        }));

        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.McpTokens.CountAsync());
    }

    [Fact]
    public async Task The_delete_of_an_admin_deletes_its_tokens()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var other = await host.CreateAdminAsync("other@example.com");
        await host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.AddRange(Token(admin), Token(admin), Token(other));
            return await c.SaveChangesAsync(ct);
        });

        await host.InUnitAsync((c, ct) => c.Admins.Where(a => a.Id == admin).ExecuteDeleteAsync(ct));

        await using var context = await host.ContextAsync();
        Assert.Equal([other], await context.McpTokens.Select(t => t.AdminId).ToListAsync());
    }

    [Fact]
    public async Task A_token_goes_through_issue_authenticate_last_use_revoke_and_cleanup()
    {
        var time = new SuiteTime(Created);
        using var host = await McpHostAsync(time);
        var admin = await host.CreateAdminAsync();
        Assert.NotNull((await AdminRowAsync(host, admin)).TokenStamp);

        var issued = await IssueAsync(host, admin);
        var first = await AuthAsync(host, issued.Token);
        var second = await AuthAsync(host, issued.Token);

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        var row = await TokenRowAsync(host, issued.Id);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 15, 0, TimeSpan.Zero), row.LastUsedAt);
        Assert.Equal("203.0.113.0", row.LastUsedIp);

        time.Advance(TimeSpan.FromSeconds(75));
        Assert.True((await AuthAsync(host, issued.Token)).Succeeded);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 16, 0, TimeSpan.Zero), (await TokenRowAsync(host, issued.Id)).LastUsedAt);

        await using (var scope = Scope(host, await CookieAsync(host, admin)))
        {
            await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().RevokeAsync(issued.Id, default);
        }

        Assert.Equal(McpTokenReasons.Revoked, (await AuthAsync(host, issued.Token)).Failure?.Message);
        Assert.Equal(McpTokenReasons.Unknown, (await AuthAsync(host, McpTokenFormat.Create().Token)).Failure?.Message);

        time.Advance(TimeSpan.FromDays(31));
        Assert.Equal(1, await host.Get<McpTokenCleanupService>().RunOnceAsync(default));
        await using var context = await host.ContextAsync();
        Assert.Equal(0, await context.McpTokens.CountAsync());
    }

    [Fact]
    public async Task Two_parallel_issues_at_9_tokens_give_one_token_and_one_too_many_tokens()
    {
        var time = new SuiteTime(Created);
        using var host = await McpHostAsync(time);
        var admin = await host.CreateAdminAsync();
        for (var i = 0; i < 9; i++)
        {
            await IssueAsync(host, admin);
        }

        using var start = new Barrier(2);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            start.SignalAndWait();
            try
            {
                await IssueAsync(host, admin);
                return "ok";
            }
            catch (McpTokenException ex)
            {
                return ex.Code;
            }
        })));

        Assert.Equal(["ok", McpTokenException.TooManyTokens], results.Order(StringComparer.Ordinal));
        await using var context = await host.ContextAsync();
        Assert.Equal(10, await context.McpTokens.CountAsync(t => t.AdminId == admin));
    }

    [Fact]
    public async Task Two_parallel_issues_with_one_TOTP_code_give_one_token_and_one_proof_replay()
    {
        var time = new SuiteTime(Created);
        using var host = await McpHostAsync(time);
        var admin = await host.CreateAdminAsync();
        var secret = await EnableTotpAsync(host, admin);
        var code = AdminKit.Auth.AdminTotp.ComputeCode(secret, AdminKit.Auth.AdminTotp.GetTimeStep(Created)).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

        using var start = new Barrier(2);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            start.SignalAndWait();
            try
            {
                await IssueAsync(host, admin, code);
                return "ok";
            }
            catch (McpTokenException ex)
            {
                return ex.Code;
            }
        })));

        Assert.Equal(["ok", McpTokenException.ProofReplay], results.Order(StringComparer.Ordinal));
        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.McpTokens.CountAsync(t => t.AdminId == admin));
        Assert.Equal(AdminKit.Auth.AdminTotp.GetTimeStep(Created), (await AdminRowAsync(host, admin)).TotpLastTimeStep);
    }

    [Fact]
    public async Task Wrong_proofs_lock_the_admin_out_with_the_sign_in_counter_and_a_correct_proof_resets_it()
    {
        var time = new SuiteTime(Created);
        using var host = await McpHostAsync(time);
        var admin = await host.CreateAdminAsync();

        await IssueAsync(host, admin);
        for (var i = 0; i < 4; i++)
        {
            var failed = await Assert.ThrowsAsync<McpTokenException>(() => IssueAsync(host, admin, "wrong horse battery staple " + i));
            Assert.Equal(McpTokenException.ProofFailed, failed.Code);
        }

        Assert.Equal(4, (await AdminRowAsync(host, admin)).AccessFailedCount);
        await IssueAsync(host, admin);
        Assert.Equal(0, (await AdminRowAsync(host, admin)).AccessFailedCount);
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<McpTokenException>(() => IssueAsync(host, admin, "wrong horse battery staple " + i));
        }

        var locked = await Assert.ThrowsAsync<McpTokenException>(() => IssueAsync(host, admin));
        Assert.Equal(McpTokenException.LockedOut, locked.Code);
    }

    private static async Task<byte[]> EnableTotpAsync(DatabaseHost host, Guid admin)
    {
        var secret = RandomNumberGenerator.GetBytes(AdminKit.Auth.AdminTotp.SecretBytes);
        var protectedSecret = host.Get<AdminKit.Auth.AdminTotpSecretProtector>().Protect(secret);
        await host.InUnitAsync((c, ct) => c.Admins.Where(a => a.Id == admin)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.TotpSecret, protectedSecret).SetProperty(a => a.MfaEnabled, true), ct));
        return secret;
    }

    private Task<DatabaseHost> McpHostAsync(SuiteTime time) =>
        DatabaseHost.CreateAsync(database, extend: (builder, kit) =>
        {
            kit.AddMcp();
            builder.Services.AddSingleton<TimeProvider>(time);
        });

    private static async Task<McpTokenIssued> IssueAsync(DatabaseHost host, Guid admin, string proof = DatabaseHost.Password)
    {
        await using var scope = Scope(host, await CookieAsync(host, admin));
        return await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().IssueAsync(new McpTokenRequest("Agent", McpTokenLifetime.SevenDays), proof, default);
    }

    private static async Task<AuthenticateResult> AuthAsync(DatabaseHost host, string token)
    {
        await using var scope = host.Host.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Authorization = "Bearer " + token;
        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        return await scope.ServiceProvider.GetRequiredService<IAdminMcpTokenAuthenticator>().AuthenticateAsync(http, default);
    }

    private static async Task<System.Security.Claims.ClaimsPrincipal> CookieAsync(DatabaseHost host, Guid admin)
    {
        var row = await AdminRowAsync(host, admin);
        return AdminClaims.Create(admin, row.DisplayName, row.Email, row.SecurityStamp, Created, mfa: true, Guid.NewGuid());
    }

    private static AsyncServiceScope Scope(DatabaseHost host, System.Security.Claims.ClaimsPrincipal user)
    {
        var scope = host.Host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(user);
        return scope;
    }

    private static async Task<AdminAccount> AdminRowAsync(DatabaseHost host, Guid admin)
    {
        await using var context = await host.ContextAsync();
        return await context.Admins.AsNoTracking().SingleAsync(a => a.Id == admin);
    }

    private static async Task<AdminMcpToken> TokenRowAsync(DatabaseHost host, Guid id)
    {
        await using var context = await host.ContextAsync();
        return await context.McpTokens.AsNoTracking().SingleAsync(t => t.Id == id);
    }

    /// <summary>A clock that moves only when the test moves it.</summary>
    private sealed class SuiteTime(DateTimeOffset start) : TimeProvider
    {
        private long _ticks = start.UtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
    }

    internal static AdminMcpToken Token(Guid admin) => new()
    {
        Id = Guid.CreateVersion7(),
        AdminId = admin,
        Name = "Agent on the build machine",
        TokenHash = SHA256.HashData(RandomNumberGenerator.GetBytes(32)),
        Prefix = "akmcp_abcdef",
        TokenStamp = "stamp-at-issue",
        ReadOnly = true,
        CreatedAt = Created,
        ExpiresAt = Created.AddDays(7),
    };
}
