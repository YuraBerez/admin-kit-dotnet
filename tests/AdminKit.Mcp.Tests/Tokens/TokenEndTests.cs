using AdminKit.Accounts;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Mcp.Tokens;
using AdminKit.Roles;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Mcp.Tests;

/// <summary>What ends a token over the endpoint: a token stamp change ends it (reads after the cache life, writes at once); a plain sign-out does not.</summary>
public sealed class TokenEndTests
{
    [Fact]
    public Task A_password_change_ends_the_token() =>
        AssertEndsAsync(async (host, admin) =>
        {
            var (scope, http) = await TokenStampSiteTests.OwnAsync(host, admin);
            await using (scope)
            {
                await scope.ServiceProvider.GetRequiredService<AdminProfileService>().ChangePasswordAsync(http, TokenWorld.Password, "violet kettle orbit 9061", default);
            }
        });

    [Fact]
    public Task Sign_out_everywhere_ends_the_token() =>
        AssertEndsAsync(async (host, admin) =>
        {
            var (scope, http) = await TokenStampSiteTests.OwnAsync(host, admin);
            await using (scope)
            {
                await scope.ServiceProvider.GetRequiredService<AdminProfileService>().SignOutOtherSessionsAsync(http, default);
            }
        });

    [Fact]
    public Task A_role_change_ends_the_token() =>
        AssertEndsAsync(async (host, admin) =>
        {
            var super = await TokenWorld.SuperAdminAsync(host.Services);
            await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, super));
            var assignments = scope.ServiceProvider.GetRequiredService<IAdminRoleAssignmentService>();
            var roles = await assignments.GetRolesAsync(admin);
            await assignments.SetRolesAsync(admin, new HashSet<Guid>(roles) { AdminBuiltInRoleIds.Manager });
        });

    [Fact]
    public Task A_CLI_password_reset_ends_the_token() =>
        AssertEndsAsync((host, admin) => TokenStampSiteTests.CliAsync(host, admin, "reset-password"));

    [Fact]
    public Task A_plain_sign_out_keeps_the_token() =>
        AssertKeepsAsync(async (host, admin) =>
        {
            var (scope, http) = await TokenStampSiteTests.OwnAsync(host, admin);
            await using (scope)
            {
                await scope.ServiceProvider.GetRequiredService<AdminSignInService>().SignOutAsync(http);
            }
        });

    [Fact]
    public Task End_other_sessions_keeps_the_token() =>
        AssertKeepsAsync(async (host, admin) =>
        {
            await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, admin));
            await scope.ServiceProvider.GetRequiredService<IAdminSessionService>().RevokeAllAsync();
        });

    private static async Task AssertEndsAsync(Func<McpHost, Guid, Task> act)
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin, readOnly: false);
        var principal = (await TokenWorld.AuthAsync(host, issued.Token)).Principal!;
        Assert.Equal(StatusCodes.Status200OK, (await TokenWorld.CallAsync(host, issued)).Response.StatusCode);

        await act(host, admin);

        Assert.Equal(McpTokenRefusal.StampChanged, await TokenAuthTests.RecheckAsync(host, principal, McpTokenUse.Write));
        time.Advance(McpTokenCache.Lifetime);
        var response = await TokenWorld.CallAsync(host, issued);
        Assert.Equal(StatusCodes.Status401Unauthorized, response.Response.StatusCode);
        Assert.Equal(McpTokenReasons.Stamp, (await TokenWorld.AuthAsync(host, issued.Token)).Failure?.Message);
    }

    private static async Task AssertKeepsAsync(Func<McpHost, Guid, Task> act)
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin, readOnly: false);
        var principal = (await TokenWorld.AuthAsync(host, issued.Token)).Principal!;

        await act(host, admin);

        Assert.Null(await TokenAuthTests.RecheckAsync(host, principal, McpTokenUse.Write));
        time.Advance(McpTokenCache.Lifetime);
        Assert.Equal(StatusCodes.Status200OK, (await TokenWorld.CallAsync(host, issued)).Response.StatusCode);
    }
}
