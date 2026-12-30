using AdminKit.Mcp.Tokens;
using AdminKit.Security;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests;

/// <summary>The issue rules of <see cref="IMcpTokenService"/> on a real host.</summary>
public sealed class TokenIssueTests
{
    [Fact]
    public async Task The_lifetime_choices_stop_at_MaxTokenLifetime_and_a_longer_lifetime_is_refused_not_cut()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, mcp: o => o.MaxTokenLifetime = TimeSpan.FromDays(7));
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, admin));
        var service = scope.ServiceProvider.GetRequiredService<IMcpTokenService>();

        var error = await Assert.ThrowsAsync<McpTokenException>(() => service.IssueAsync(new McpTokenRequest("Agent", McpTokenLifetime.ThirtyDays), TokenWorld.Password, default));
        var undefined = await Assert.ThrowsAsync<McpTokenException>(() => service.IssueAsync(new McpTokenRequest("Agent", (McpTokenLifetime)2), TokenWorld.Password, default));

        Assert.Equal([McpTokenLifetime.OneDay, McpTokenLifetime.SevenDays], service.Lifetimes);
        Assert.Equal(McpTokenException.LifetimeNotAllowed, error.Code);
        Assert.Equal(McpTokenException.LifetimeNotAllowed, undefined.Code);
    }

    [Fact]
    public async Task A_token_is_stored_as_its_hash_and_prefix_read_only_by_default_and_audited_without_the_text()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        var issued = await TokenWorld.IssueAsync(host.Services, admin, name: "  Build agent  ");

        await using var db = await host.Services.GetRequiredService<AdminKit.Data.AdminDbContextFactory>().CreateAsync();
        var row = await db.McpTokens.AsNoTracking().SingleAsync();
        Assert.Equal(issued.Id, row.Id);
        Assert.Equal("Build agent", row.Name);
        Assert.Equal(McpTokenFormat.Hash(issued.Token), row.TokenHash);
        Assert.Equal(issued.Token[..12], row.Prefix);
        Assert.True(row.ReadOnly);
        Assert.Equal(TokenWorld.Start.AddDays(7), row.ExpiresAt);
        Assert.Equal((await TokenWorld.RowAsync(host.Services, admin)).TokenStamp, row.TokenStamp);
        var entry = Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.CreateAction));
        Assert.Equal(admin.ToString(), entry.ActorId);
        Assert.Equal(admin.ToString(), entry.TargetId);
        Assert.Contains(issued.Prefix, entry.After, StringComparison.Ordinal);
        Assert.Contains("Build agent", entry.After, StringComparison.Ordinal);
        Assert.DoesNotContain(issued.Token, entry.After, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("tab\there")]
    [InlineData("line\nbreak")]
    public async Task A_name_that_is_empty_or_has_control_characters_is_refused(string name)
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, name: name));

        Assert.Equal(McpTokenException.NameInvalid, error.Code);
    }

    [Fact]
    public async Task A_name_of_100_characters_passes_and_one_of_101_is_refused()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        await TokenWorld.IssueAsync(host.Services, admin, name: new string('a', 100));
        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin, name: new string('a', 101)));

        Assert.Equal(McpTokenException.NameInvalid, error.Code);
    }

    [Fact]
    public async Task The_11th_usable_token_is_refused_and_revoked_expired_and_idle_tokens_do_not_count()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, mcp: o => o.TokenIdleTimeout = TimeSpan.FromDays(1));
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var idle = await TokenWorld.IssueAsync(host.Services, admin);
        var expiring = await TokenWorld.IssueAsync(host.Services, admin, lifetime: McpTokenLifetime.OneDay);
        time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        var revoked = await TokenWorld.IssueAsync(host.Services, admin);
        await using (var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, admin)))
        {
            await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().RevokeAsync(revoked.Id, default);
        }

        for (var i = 0; i < 10; i++)
        {
            await TokenWorld.IssueAsync(host.Services, admin, name: $"Agent {i}");
        }

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenWorld.IssueAsync(host.Services, admin));

        Assert.Equal(McpTokenException.TooManyTokens, error.Code);
        await using var list = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, admin));
        var usable = await list.ServiceProvider.GetRequiredService<IMcpTokenService>().ListAsync(null, default);
        Assert.Equal(10, usable.Count);
        Assert.DoesNotContain(usable, t => t.Id == idle.Id || t.Id == expiring.Id || t.Id == revoked.Id);
    }

    [Fact]
    public async Task Tokens_of_an_older_token_stamp_do_not_count()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        for (var i = 0; i < 10; i++)
        {
            await TokenWorld.IssueAsync(host.Services, admin, name: $"Agent {i}");
        }

        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.TokenStamp, "new"), ct));

        await TokenWorld.IssueAsync(host.Services, admin);
    }

    [Fact]
    public async Task Mfa_until_is_the_absolute_session_limit_after_issue_only_in_an_MFA_session()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        var mfa = await TokenWorld.IssueAsync(host.Services, admin, mfa: true);
        var plain = await TokenWorld.IssueAsync(host.Services, admin, mfa: false);

        Assert.Equal(TokenWorld.Start.AddHours(8), mfa.MfaUntil);
        Assert.Null(plain.MfaUntil);
    }

    [Fact]
    public async Task Mfa_until_is_never_after_the_end_of_the_MFA_session_that_issued_the_token()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        // The session signed in 7 hours ago; its absolute limit (8 hours) ends in 1 hour.
        var late = await TokenWorld.CookieAsync(host.Services, admin, signedInAt: TokenWorld.Start.AddHours(-7));
        McpTokenIssued issued;
        DateTimeOffset? shown;
        await using (var scope = TokenWorld.Scope(host.Services, late))
        {
            var service = scope.ServiceProvider.GetRequiredService<IMcpTokenService>();
            shown = service.MfaUntilFor(McpTokenLifetime.SevenDays);
            issued = await service.IssueAsync(new McpTokenRequest("Agent", McpTokenLifetime.SevenDays), TokenWorld.Password, default);
        }

        Assert.Equal(TokenWorld.Start.AddHours(1), issued.MfaUntil);
        Assert.Equal(issued.MfaUntil, shown);

        time.Advance(TimeSpan.FromHours(1));
        var result = await TokenWorld.AuthAsync(host, issued.Token);
        Assert.True(result.Succeeded);
        Assert.False(AdminClaims.IsMfa(result.Principal!));
    }

    [Fact]
    public async Task A_cookie_without_a_sign_in_time_issues_a_token_that_is_not_MFA_grade()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var cookie = await TokenWorld.CookieAsync(host.Services, admin);
        var identity = (System.Security.Claims.ClaimsIdentity)cookie.Identity!;
        identity.RemoveClaim(identity.FindFirst(AdminClaims.AuthTime));

        await using var scope = TokenWorld.Scope(host.Services, cookie);
        var issued = await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().IssueAsync(new McpTokenRequest("Agent", McpTokenLifetime.SevenDays), TokenWorld.Password, default);

        Assert.Null(issued.MfaUntil);
    }

    [Fact]
    public async Task Mfa_until_is_never_after_the_expiry()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, services: s => s.Configure<AdminKitOptions>(o => o.Session.AbsoluteTimeout = TimeSpan.FromDays(2)));
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        var issued = await TokenWorld.IssueAsync(host.Services, admin, mfa: true, lifetime: McpTokenLifetime.OneDay);

        Assert.Equal(issued.ExpiresAt, issued.MfaUntil);
    }

    [Fact]
    public async Task The_stored_mfa_until_stays_when_the_session_option_changes_later()
    {
        var time = new ManualTime(TokenWorld.Start);
        var connection = TokenWorld.NewConnection();
        McpTokenIssued issued;
        await using (var first = await TokenWorld.StartAsync(time, connection: connection))
        {
            var admin = await TokenWorld.AdminAsync(first.Services, "ada@example.com", [McpPermissions.Use]);
            issued = await TokenWorld.IssueAsync(first.Services, admin, mfa: true);
        }

        await using var second = await TokenWorld.StartAsync(time, connection: connection, services: s => s.Configure<AdminKitOptions>(o => o.Session.AbsoluteTimeout = TimeSpan.FromDays(3)));
        time.Advance(TimeSpan.FromHours(9));

        var result = await TokenWorld.AuthAsync(second, issued.Token);

        Assert.True(result.Succeeded);
        Assert.False(AdminClaims.IsMfa(result.Principal!));
    }

    [Fact]
    public async Task A_token_principal_cannot_issue_list_or_revoke()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use, McpPermissions.ManageTokens]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        var principal = (await TokenWorld.AuthAsync(host, issued.Token)).Principal!;
        await using var scope = TokenWorld.Scope(host.Services, principal);
        var service = scope.ServiceProvider.GetRequiredService<IMcpTokenService>();

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.IssueAsync(new McpTokenRequest("More", McpTokenLifetime.ThirtyDays), TokenWorld.Password, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.ListAsync(null, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.RevokeAsync(issued.Id, default));
    }

    [Fact]
    public async Task An_admin_without_use_cannot_issue()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", []);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => TokenWorld.IssueAsync(host.Services, admin));
    }

    [Fact]
    public async Task A_stale_session_stamp_gets_session_ended_with_no_row_no_counted_attempt_and_a_failed_audit_entry()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var stale = await TokenWorld.CookieAsync(host.Services, admin);
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.SecurityStamp, "after-sign-out-everywhere"), ct));
        await using var scope = TokenWorld.Scope(host.Services, stale);

        var error = await Assert.ThrowsAsync<McpTokenException>(() => scope.ServiceProvider.GetRequiredService<IMcpTokenService>().IssueAsync(new McpTokenRequest("Agent", McpTokenLifetime.OneDay), TokenWorld.Password, default));

        Assert.Equal(McpTokenException.SessionEnded, error.Code);
        await using var db = await host.Services.GetRequiredService<AdminKit.Data.AdminDbContextFactory>().CreateAsync();
        Assert.Equal(0, await db.McpTokens.CountAsync());
        Assert.Equal(0, (await TokenWorld.RowAsync(host.Services, admin)).AccessFailedCount);
        var entry = Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.CreateAction));
        Assert.Equal("failed", entry.Outcome);
        Assert.Equal(McpTokenException.SessionEnded, entry.Reason);
    }

    [Fact]
    public async Task An_inactive_admin_cannot_issue()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var cookie = await TokenWorld.CookieAsync(host.Services, admin);
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsActive, false), ct));
        await using var scope = TokenWorld.Scope(host.Services, cookie);

        // The permission evaluator already refuses an inactive admin; the row check under the lock is the second wall.
        await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.ServiceProvider.GetRequiredService<IMcpTokenService>().IssueAsync(new McpTokenRequest("Agent", McpTokenLifetime.OneDay), TokenWorld.Password, default));
        await using var db = await host.Services.GetRequiredService<AdminKit.Data.AdminDbContextFactory>().CreateAsync();
        Assert.Equal(0, await db.McpTokens.CountAsync());
    }

    [Fact]
    public async Task An_admin_row_without_a_token_stamp_gets_one_at_the_first_issue()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use], tokenStamp: false);
        Assert.Null((await TokenWorld.RowAsync(host.Services, admin)).TokenStamp);

        var issued = await TokenWorld.IssueAsync(host.Services, admin);

        var stamp = (await TokenWorld.RowAsync(host.Services, admin)).TokenStamp;
        Assert.NotNull(stamp);
        Assert.True((await TokenWorld.AuthAsync(host, issued.Token)).Succeeded);
    }

    [Fact]
    public async Task Two_parallel_issues_at_9_tokens_give_one_token_and_one_too_many_tokens()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        for (var i = 0; i < 9; i++)
        {
            await TokenWorld.IssueAsync(host.Services, admin, name: $"Agent {i}");
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try
            {
                await TokenWorld.IssueAsync(host.Services, admin);
                return "ok";
            }
            catch (McpTokenException ex)
            {
                return ex.Code;
            }
        }));

        Assert.Equal(["ok", McpTokenException.TooManyTokens], results.Order());
    }
}
