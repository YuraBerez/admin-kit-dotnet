using System.Net;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Hosting;
using AdminKit.Mcp.Tokens;
using AdminKit.Roles;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Mcp.Tests;

/// <summary>The bearer authentication of a token on a real host: refusals, principal, cache, re-check, last use and permission.</summary>
public sealed class TokenAuthTests
{
    [Fact]
    public async Task A_valid_token_calls_the_endpoint()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);

        var response = await TokenWorld.CallAsync(host, issued);

        Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
    }

    [Fact]
    public async Task No_header_gets_401_bearer_and_is_not_counted()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);

        for (var i = 0; i < 15; i++)
        {
            var response = await TokenWorld.CallAsync(host, authorization: null);
            Assert.Equal(StatusCodes.Status401Unauthorized, response.Response.StatusCode);
            Assert.Equal("Bearer", response.Response.Headers.WWWAuthenticate.ToString());
        }
    }

    [Theory]
    [InlineData("Basic YWRhOnNlY3JldA==")]
    [InlineData("Bearer good")]
    [InlineData("Bearer akmcp_short")]
    public async Task Another_scheme_or_shape_gets_401_with_no_database_read(string header)
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var before = TokenWorld.Commands(host, "mcp_tokens");

        var response = await TokenWorld.CallAsync(host, header);

        Assert.Equal(StatusCodes.Status401Unauthorized, response.Response.StatusCode);
        Assert.Equal(before, TokenWorld.Commands(host, "mcp_tokens"));
        var result = await TokenWorld.AuthAsync(host, header["Bearer ".Length..]);
        Assert.Equal(McpTokenReasons.BadRequest, result.Failure?.Message);
    }

    [Fact]
    public async Task An_unknown_token_is_refused()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);

        var result = await TokenWorld.AuthAsync(host, McpTokenFormat.Create().Token);

        Assert.Equal(McpTokenReasons.Unknown, result.Failure?.Message);
        Assert.Empty(await TokenWorld.AuditAsync(host.Services, McpRejectedAudit.Action));
    }

    [Fact]
    public async Task A_token_expires_at_the_exact_instant()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin, lifetime: McpTokenLifetime.OneDay);

        time.Advance(TimeSpan.FromDays(1) - TimeSpan.FromTicks(1));
        var before = await TokenWorld.AuthAsync(host, issued.Token);
        time.Advance(TimeSpan.FromTicks(1));
        var at = await TokenWorld.AuthAsync(host, issued.Token);

        Assert.True(before.Succeeded);
        Assert.Equal(McpTokenReasons.Expired, at.Failure?.Message);
    }

    [Fact]
    public async Task A_never_used_token_is_idle_after_the_idle_timeout_since_creation()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, mcp: o => o.TokenIdleTimeout = TimeSpan.FromDays(1));
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);

        time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromTicks(1));

        Assert.Equal(McpTokenReasons.Idle, (await TokenWorld.AuthAsync(host, issued.Token)).Failure?.Message);
    }

    [Fact]
    public async Task A_used_token_is_idle_after_the_idle_timeout_since_the_last_use()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, mcp: o => o.TokenIdleTimeout = TimeSpan.FromDays(1));
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        time.Advance(TimeSpan.FromHours(20));
        Assert.True((await TokenWorld.AuthAsync(host, issued.Token)).Succeeded);

        time.Advance(TimeSpan.FromHours(23));
        var stillUsable = await TokenWorld.AuthAsync(host, issued.Token);
        time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        var idle = await TokenWorld.AuthAsync(host, issued.Token);

        Assert.True(stillUsable.Succeeded);
        Assert.Equal(McpTokenReasons.Idle, idle.Failure?.Message);
    }

    [Fact]
    public async Task A_revoked_token_is_refused_at_once_on_this_instance_and_audited_once_a_minute()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        Assert.Equal(StatusCodes.Status200OK, (await TokenWorld.CallAsync(host, issued)).Response.StatusCode);

        await RevokeAsync(host, admin, issued.Id);
        var first = await TokenWorld.CallAsync(host, issued);
        var second = await TokenWorld.CallAsync(host, issued);

        Assert.Equal(StatusCodes.Status401Unauthorized, first.Response.StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, second.Response.StatusCode);
        Assert.Equal(McpTokenReasons.Revoked, (await TokenWorld.AuthAsync(host, issued.Token)).Failure?.Message);
        var entry = Assert.Single(await TokenWorld.AuditAsync(host.Services, McpRejectedAudit.Action));
        Assert.Equal("system:mcp", entry.ActorId);
        Assert.Equal("admin", entry.TargetType);
        Assert.Equal(admin.ToString(), entry.TargetId);
        Assert.Equal("mcp", entry.Via);
        Assert.Contains(issued.Id.ToString(), entry.After, StringComparison.Ordinal);
        Assert.Contains("revoked", entry.After, StringComparison.Ordinal);

        time.Advance(TimeSpan.FromMinutes(1));
        await TokenWorld.CallAsync(host, issued);
        Assert.Equal(2, (await TokenWorld.AuditAsync(host.Services, McpRejectedAudit.Action)).Count);
    }

    [Fact]
    public async Task An_inactive_admin_is_refused()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsActive, false), ct));

        Assert.Equal(McpTokenReasons.Inactive, (await TokenWorld.AuthAsync(host, issued.Token)).Failure?.Message);
    }

    [Fact]
    public async Task A_changed_token_stamp_is_refused()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.TokenStamp, "renewed"), ct));

        Assert.Equal(McpTokenReasons.Stamp, (await TokenWorld.AuthAsync(host, issued.Token)).Failure?.Message);
    }

    [Fact]
    public async Task A_locked_out_admin_keeps_its_tokens()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.AccessFailedCount, 10).SetProperty(a => a.LockoutEnd, TokenWorld.Start.AddHours(1)), ct));

        Assert.True((await TokenWorld.AuthAsync(host, issued.Token)).Succeeded);
    }

    [Fact]
    public async Task The_principal_has_one_AdminKit_identity_with_the_token_claims_and_no_stamp_or_password_claim()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var readOnly = await TokenWorld.IssueAsync(host.Services, admin, mfa: false);
        var writer = await TokenWorld.IssueAsync(host.Services, admin, mfa: false, readOnly: false);

        var result = await TokenWorld.AuthAsync(host, readOnly.Token);
        var write = (await TokenWorld.AuthAsync(host, writer.Token)).Principal!;

        Assert.Equal(AdminMcpAuthentication.Scheme, result.Ticket!.AuthenticationScheme);
        var identity = Assert.Single(result.Principal!.Identities);
        Assert.Equal("AdminKit", identity.AuthenticationType);
        Assert.Equal(admin.ToString(), identity.FindFirst(ClaimTypes.NameIdentifier)?.Value);
        Assert.Equal((await TokenWorld.RowAsync(host.Services, admin)).DisplayName, identity.FindFirst(ClaimTypes.Name)?.Value);
        Assert.Equal(readOnly.Id.ToString(), identity.FindFirst(AdminClaims.TokenId)?.Value);
        Assert.Equal("mcp", identity.FindFirst(AdminClaims.Via)?.Value);
        Assert.Equal("true", identity.FindFirst(AdminMcpClaims.ReadOnly)?.Value);
        Assert.Null(identity.FindFirst(AdminClaims.Stamp));
        Assert.Null(identity.FindFirst(AdminClaims.SessionId));
        Assert.Empty(identity.FindAll(AdminClaims.Amr));
        Assert.Null(write.FindFirst(AdminMcpClaims.ReadOnly));
    }

    [Fact]
    public async Task Amr_mfa_is_there_one_tick_before_mfa_until_and_gone_at_it_also_from_the_cache()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin, mfa: true);
        var selects = Selects(host);

        time.Advance(TimeSpan.FromHours(8) - TimeSpan.FromTicks(1) - TimeSpan.FromSeconds(5));
        Assert.True(AdminClaims.IsMfa((await TokenWorld.AuthAsync(host, issued.Token)).Principal!));
        time.Advance(TimeSpan.FromSeconds(5));
        var before = await TokenWorld.AuthAsync(host, issued.Token);
        time.Advance(TimeSpan.FromTicks(1));
        var at = await TokenWorld.AuthAsync(host, issued.Token);

        Assert.True(AdminClaims.IsMfa(before.Principal!));
        Assert.True(at.Succeeded);
        Assert.False(AdminClaims.IsMfa(at.Principal!));
        Assert.Equal(selects + 1, Selects(host));
    }

    [Fact]
    public async Task A_sensitive_permission_is_refused_after_the_mfa_window_and_a_non_sensitive_one_passes()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use, AdminKitPermissions.AuditRead]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin, mfa: true);

        var inside = await CheckAsync(host, issued, AdminKitPermissions.AuditRead);
        time.Advance(TimeSpan.FromHours(8));
        var after = await CheckAsync(host, issued, AdminKitPermissions.AuditRead);
        var use = await CheckAsync(host, issued, McpPermissions.Use);

        Assert.Null(inside);
        Assert.Equal(AdminForbiddenReason.MfaRequired, after);
        Assert.Null(use);
    }

    [Fact]
    public async Task A_revoke_on_another_instance_passes_reads_inside_the_cache_life_the_recheck_refuses_at_once_and_auth_after()
    {
        var time = new ManualTime(TokenWorld.Start);
        var connection = TokenWorld.NewConnection();
        await using var first = await TokenWorld.StartAsync(time, connection: connection);
        await using var second = await TokenWorld.StartAsync(time, connection: connection);
        var admin = await TokenWorld.AdminAsync(first.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(first.Services, admin, readOnly: false);
        var principal = (await TokenWorld.AuthAsync(second, issued.Token)).Principal!;

        await RevokeAsync(first, admin, issued.Id);

        Assert.True((await TokenWorld.AuthAsync(second, issued.Token)).Succeeded);
        Assert.Equal(McpTokenRefusal.Revoked, await RecheckAsync(second, principal, McpTokenUse.Write));
        Assert.Equal(McpTokenRefusal.Revoked, await RecheckAsync(second, principal, McpTokenUse.Reveal));
        time.Advance(McpTokenCache.Lifetime);
        Assert.Equal(McpTokenReasons.Revoked, (await TokenWorld.AuthAsync(second, issued.Token)).Failure?.Message);
    }

    [Fact]
    public async Task The_recheck_refuses_a_read_only_token_for_write_and_reveal_and_passes_a_writer()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var readOnly = (await TokenWorld.AuthAsync(host, (await TokenWorld.IssueAsync(host.Services, admin)).Token)).Principal!;
        var writer = (await TokenWorld.AuthAsync(host, (await TokenWorld.IssueAsync(host.Services, admin, readOnly: false)).Token)).Principal!;
        var cookie = await TokenWorld.CookieAsync(host.Services, admin);

        Assert.Equal(McpTokenRefusal.ReadOnly, await RecheckAsync(host, readOnly, McpTokenUse.Write));
        Assert.Equal(McpTokenRefusal.ReadOnly, await RecheckAsync(host, readOnly, McpTokenUse.Reveal));
        Assert.Null(await RecheckAsync(host, writer, McpTokenUse.Write));
        Assert.Null(await RecheckAsync(host, writer, McpTokenUse.Reveal));
        Assert.Equal(McpTokenRefusal.NotToken, await RecheckAsync(host, cookie, McpTokenUse.Write));
    }

    [Fact]
    public async Task The_recheck_refuses_an_expired_token_a_stamp_change_and_an_inactive_admin()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var principal = (await TokenWorld.AuthAsync(host, (await TokenWorld.IssueAsync(host.Services, admin, readOnly: false, lifetime: McpTokenLifetime.OneDay)).Token)).Principal!;

        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsActive, false), ct));
        Assert.Equal(McpTokenRefusal.AdminInactive, await RecheckAsync(host, principal, McpTokenUse.Write));
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.TokenStamp, "renewed"), ct));
        Assert.Equal(McpTokenRefusal.StampChanged, await RecheckAsync(host, principal, McpTokenUse.Write));
        time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(McpTokenRefusal.Expired, await RecheckAsync(host, principal, McpTokenUse.Write));
    }

    [Fact]
    public async Task The_last_use_is_written_once_in_a_minute_and_once_more_in_the_next()
    {
        var time = new ManualTime(TokenWorld.Start.AddSeconds(30));
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        var ip = IPAddress.Parse("203.0.113.77");

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(StatusCodes.Status200OK, (await TokenWorld.CallAsync(host, issued, ip)).Response.StatusCode);
            time.Advance(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(1, Updates(host));
        var row = await TokenRowAsync(host, issued.Id);
        Assert.Equal(TokenWorld.Start, row.LastUsedAt);
        Assert.Equal("203.0.113.0", row.LastUsedIp);

        time.Advance(TimeSpan.FromSeconds(40));
        await TokenWorld.CallAsync(host, issued, ip);
        await TokenWorld.CallAsync(host, issued, ip);

        Assert.Equal(2, Updates(host));
        Assert.Equal(TokenWorld.Start.AddMinutes(1), (await TokenRowAsync(host, issued.Id)).LastUsedAt);
    }

    [Fact]
    public async Task An_admin_whose_role_loses_use_gets_403_with_no_redirect_and_no_cookie()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use, AdminKitPermissions.AuditRead]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        Assert.Equal(StatusCodes.Status200OK, (await TokenWorld.CallAsync(host, issued)).Response.StatusCode);

        var super = await TokenWorld.SuperAdminAsync(host.Services);
        await using (var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, super)))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IAdminRoleService>();
            var roleId = await RoleOfAsync(host, admin);
            var role = (await roles.GetAsync(roleId))!;
            await roles.UpdateAsync(roleId, role.Version, role.Name, null, new HashSet<string> { AdminKitPermissions.AuditRead });
        }

        var response = await TokenWorld.CallAsync(host, issued);

        Assert.Equal(StatusCodes.Status403Forbidden, response.Response.StatusCode);
        Assert.False(response.Response.Headers.ContainsKey("Location"));
        Assert.False(response.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Fact]
    public void The_policy_has_the_bearer_scheme_an_authenticated_user_and_the_use_requirement_and_passes_the_start_check()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o => o.UseSqlite("Data Source=unused.db")).AddMcp();
        using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
        var authentication = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;

        var policy = authorization.GetPolicy(AdminMcpAuthentication.Policy)!;

        Assert.Equal([AdminMcpAuthentication.Scheme], policy.AuthenticationSchemes);
        var expected = new AdminPermissionAttribute(McpPermissions.Use).GetRequirements().Single();
        var requirement = Assert.Single(policy.Requirements, r => r.GetType() == expected.GetType());
        Assert.Equal(McpPermissions.Use, requirement.GetType().GetProperty("Permission")!.GetValue(requirement));
        Assert.Empty(AdminBranchEndpoint.Validate([AdminMcpEndpoint.Registration], authentication, authorization));
    }

    [Fact]
    public async Task A_thousand_unknown_tokens_leave_the_cache_empty()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, mcp: o => o.RateLimits.FailedAuthenticationsPerMinute = 5000);

        for (var i = 0; i < 1000; i++)
        {
            await TokenWorld.AuthAsync(host, McpTokenFormat.Create().Token);
        }

        Assert.Equal(0, host.Services.GetRequiredService<McpTokenCache>().Count);
    }

    internal static async Task RevokeAsync(McpHost host, Guid adminId, Guid tokenId)
    {
        await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, adminId));
        await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().RevokeAsync(tokenId, default);
    }

    internal static async Task<McpTokenRefusal?> RecheckAsync(McpHost host, ClaimsPrincipal principal, McpTokenUse use)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMcpTokenCheck>().CheckAsync(principal, use, default);
    }

    internal static int Selects(McpHost host) => TokenWorld.Commands(host, "mcp_tokens", "SELECT");

    private static int Updates(McpHost host) => TokenWorld.Commands(host, "mcp_tokens", "UPDATE");

    private static async Task<AdminForbiddenReason?> CheckAsync(McpHost host, McpTokenIssued issued, string permission)
    {
        var principal = (await TokenWorld.AuthAsync(host, issued.Token)).Principal!;
        await using var scope = TokenWorld.Scope(host.Services, principal);
        return await scope.ServiceProvider.GetRequiredService<AdminPermissionEvaluator>().CheckAsync(principal, AdminClaims.IsMfa(principal), permission, default);
    }

    private static async Task<AdminMcpToken> TokenRowAsync(McpHost host, Guid id)
    {
        await using var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        return await db.McpTokens.AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private static async Task<Guid> RoleOfAsync(McpHost host, Guid adminId)
    {
        await using var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        return await db.RoleAssignments.Where(a => a.AdminId == adminId).Select(a => a.RoleId).SingleAsync();
    }
}
