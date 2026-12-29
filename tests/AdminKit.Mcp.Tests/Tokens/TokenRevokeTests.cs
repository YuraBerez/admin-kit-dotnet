using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Mcp.Tokens;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests;

/// <summary>Revoke and list: own tokens, another admin's tokens with <c>adminkit_mcp.tokens.manage</c> and rule A3.</summary>
public sealed class TokenRevokeTests
{
    [Fact]
    public async Task An_admin_revokes_an_own_token_without_any_permission_and_a_second_revoke_changes_nothing()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.RoleAssignments.Where(a => a.AdminId == admin).ExecuteDeleteAsync(ct));
        host.Services.GetRequiredService<Authorization.AdminPermissionCache>().Invalidate();

        await TokenAuthTests.RevokeAsync(host, admin, issued.Id);
        time.Advance(TimeSpan.FromMinutes(5));
        await TokenAuthTests.RevokeAsync(host, admin, issued.Id);

        var row = await RowAsync(host, issued.Id);
        Assert.Equal(TokenWorld.Start, row.RevokedAt);
        Assert.Equal(admin.ToString(), row.RevokedBy);
        var entry = Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.RevokeAction));
        Assert.Equal("own", entry.Reason);
        Assert.Contains(issued.Prefix, entry.After, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_token_ID_is_not_found()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);

        var error = await Assert.ThrowsAsync<McpTokenException>(() => TokenAuthTests.RevokeAsync(host, admin, Guid.NewGuid()));

        Assert.Equal(McpTokenException.NotFound, error.Code);
    }

    [Fact]
    public async Task Another_admins_token_needs_manage_with_an_MFA_session()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var owner = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var plain = await TokenWorld.AdminAsync(host.Services, "bob@example.com", [McpPermissions.Use]);
        var manager = await TokenWorld.AdminAsync(host.Services, "cid@example.com", [McpPermissions.Use, McpPermissions.ManageTokens]);
        var issued = await TokenWorld.IssueAsync(host.Services, owner);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => RevokeAsAsync(host, plain, issued.Id, mfa: true));
        var noMfa = await Assert.ThrowsAsync<AdminForbiddenException>(() => RevokeAsAsync(host, manager, issued.Id, mfa: false));
        Assert.Equal(AdminForbiddenReason.MfaRequired, noMfa.Reason);
        Assert.Null((await RowAsync(host, issued.Id)).RevokedAt);

        await RevokeAsAsync(host, manager, issued.Id, mfa: true);

        Assert.Equal(manager.ToString(), (await RowAsync(host, issued.Id)).RevokedBy);
        Assert.Equal("other", Assert.Single(await TokenWorld.AuditAsync(host.Services, McpTokenService.RevokeAction)).Reason);
        Assert.Equal(McpTokenReasons.Revoked, (await TokenWorld.AuthAsync(host, issued.Token)).Failure?.Message);
    }

    [Fact]
    public async Task Rule_A3_refuses_a_manager_whose_permissions_do_not_cover_the_owner()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var owner = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use, AdminKitPermissions.AuditRead]);
        var manager = await TokenWorld.AdminAsync(host.Services, "cid@example.com", [McpPermissions.Use, McpPermissions.ManageTokens]);
        var issued = await TokenWorld.IssueAsync(host.Services, owner);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => RevokeAsAsync(host, manager, issued.Id, mfa: true));

        Assert.Null((await RowAsync(host, issued.Id)).RevokedAt);
    }

    [Fact]
    public async Task The_list_of_another_admin_needs_manage_and_shows_no_secret()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var owner = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var plain = await TokenWorld.AdminAsync(host.Services, "bob@example.com", [McpPermissions.Use]);
        var manager = await TokenWorld.AdminAsync(host.Services, "cid@example.com", [McpPermissions.Use, McpPermissions.ManageTokens]);
        var issued = await TokenWorld.IssueAsync(host.Services, owner);

        await using (var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, plain)))
        {
            await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.ServiceProvider.GetRequiredService<IMcpTokenService>().ListAsync(owner, default));
        }

        await using var managerScope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, manager));
        var list = await managerScope.ServiceProvider.GetRequiredService<IMcpTokenService>().ListAsync(owner, default);

        var summary = Assert.Single(list);
        Assert.Equal(issued.Id, summary.Id);
        Assert.Equal(issued.Prefix, summary.Prefix);
        Assert.DoesNotContain(issued.Token, summary.ToString(), StringComparison.Ordinal);
    }

    private static async Task RevokeAsAsync(McpHost host, Guid caller, Guid tokenId, bool mfa)
    {
        await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, caller, mfa));
        await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().RevokeAsync(tokenId, default);
    }

    private static async Task<AdminMcpToken> RowAsync(McpHost host, Guid id)
    {
        await using var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        return await db.McpTokens.AsNoTracking().SingleAsync(t => t.Id == id);
    }
}
