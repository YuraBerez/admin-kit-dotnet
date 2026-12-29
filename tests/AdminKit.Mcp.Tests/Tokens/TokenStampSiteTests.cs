using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using AdminKit.Accounts;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Cli;
using AdminKit.Entities;
using AdminKit.Mcp.Tokens;
using AdminKit.Roles;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests;

/// <summary>
/// Every call site of a stamp renewal in the core (decision A of ADR-0024): each one renews the token stamp,
/// except the plain sign-out. And the actions that change no stamp.
/// </summary>
public sealed class TokenStampSiteTests
{
    private const string NewPassword = "violet kettle orbit 9061";

    [Fact]
    public Task Site_1_own_password_change_renews_the_token_stamp() =>
        AssertRenewedAsync(async (host, admin) =>
        {
            var (scope, http) = await OwnAsync(host, admin);
            await using (scope)
            {
                await scope.ServiceProvider.GetRequiredService<AdminProfileService>().ChangePasswordAsync(http, TokenWorld.Password, NewPassword, default);
            }
        });

    [Fact]
    public Task Site_2_recovery_code_regeneration_renews_the_token_stamp() =>
        AssertRenewedAsync(async (host, admin) =>
        {
            var secret = await EnableTotpAsync(host, admin);
            var (scope, http) = await OwnAsync(host, admin);
            await using (scope)
            {
                // No stored session: the refresh after the change ends the request session; the change and its stamps commit before.
                await scope.ServiceProvider.GetRequiredService<AdminProfileService>().RegenerateRecoveryCodesAsync(http, Code(host, secret), default);
            }
        });

    [Fact]
    public Task Site_3_own_sign_out_everywhere_renews_the_token_stamp() =>
        AssertRenewedAsync(async (host, admin) =>
        {
            var (scope, http) = await OwnAsync(host, admin);
            await using (scope)
            {
                await scope.ServiceProvider.GetRequiredService<AdminProfileService>().SignOutOtherSessionsAsync(http, default);
            }
        });

    [Fact]
    public Task Site_4_deactivate_renews_the_token_stamp() =>
        AssertRenewedAsync((host, admin) => ManageAsync(host, (s, version) => s.DeactivateAsync(admin, version), admin));

    [Fact]
    public Task Site_5_reactivate_renews_the_token_stamp() =>
        AssertRenewedAsync(
            (host, admin) => ManageAsync(host, (s, version) => s.ReactivateAsync(admin, version), admin),
            arrange: (host, admin) => TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsActive, false), ct)));

    [Fact]
    public Task Site_6_MFA_reset_by_an_admin_renews_the_token_stamp() =>
        AssertRenewedAsync(
            (host, admin) => ManageAsync(host, (s, version) => s.ResetMfaAsync(admin, version), admin),
            arrange: async (host, admin) => await EnableTotpAsync(host, admin));

    [Fact]
    public Task Site_7_sign_out_everywhere_by_an_admin_renews_the_token_stamp() =>
        AssertRenewedAsync((host, admin) => ManageAsync(host, (s, version) => s.SignOutEverywhereAsync(admin, version), admin));

    [Fact]
    public Task Site_8_a_password_reset_link_renews_the_token_stamp() =>
        AssertRenewedAsync((host, admin) => ManageAsync(host, (s, version) => s.CreatePasswordResetAsync(admin, version), admin));

    [Fact]
    public async Task Site_9_a_password_reset_by_the_link_renews_the_token_stamp()
    {
        string? link = null;
        await AssertRenewedAsync(
            async (host, _) =>
            {
                await using var scope = host.Services.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<AdminLinkService>().ResetPasswordAsync(link, NewPassword, default);
                Assert.Equal(AdminLinkOutcome.Succeeded, result.Outcome);
            },
            arrange: async (host, admin) =>
            {
                var super = await TokenWorld.SuperAdminAsync(host.Services);
                await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, super));
                var version = (await TokenWorld.RowAsync(host.Services, admin)).Version;
                link = (await scope.ServiceProvider.GetRequiredService<IAdminManagementService>().CreatePasswordResetAsync(admin, version)).Token;
            });
    }

    [Fact]
    public Task Site_10_a_role_change_renews_the_token_stamp() =>
        AssertRenewedAsync(async (host, admin) =>
        {
            var super = await TokenWorld.SuperAdminAsync(host.Services);
            await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, super));
            await scope.ServiceProvider.GetRequiredService<IAdminRoleAssignmentService>().SetRolesAsync(admin, new HashSet<Guid> { AdminBuiltInRoleIds.Manager });
        });

    [Fact]
    public Task Site_11_CLI_reset_mfa_renews_the_token_stamp() =>
        AssertRenewedAsync((host, admin) => CliAsync(host, admin, "reset-mfa"));

    [Fact]
    public Task Site_12_CLI_reset_password_renews_the_token_stamp() =>
        AssertRenewedAsync((host, admin) => CliAsync(host, admin, "reset-password"));

    [Fact]
    public Task Site_13_an_own_re_enrollment_renews_the_token_stamp() =>
        AssertRenewedAsync(async (host, admin) =>
        {
            var enrollment = host.Services.GetRequiredService<AdminEnrollmentService>();
            var secret = await enrollment.RestartPendingSecretAsync(admin, default);
            var stamp = (await TokenWorld.RowAsync(host.Services, admin)).SecurityStamp;
            var result = await enrollment.ConfirmAsync(admin, Code(host, secret), null, default, stamp);
            Assert.Equal(CredentialOutcome.Succeeded, result.Outcome);
        });

    [Fact]
    public Task Site_14_an_enrollment_at_sign_in_renews_the_token_stamp() =>
        AssertRenewedAsync(async (host, admin) =>
        {
            var enrollment = host.Services.GetRequiredService<AdminEnrollmentService>();
            var secret = await enrollment.RestartPendingSecretAsync(admin, default);
            var nonce = RandomNumberGenerator.GetBytes(32);
            await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.PendingSignInHash, nonce).SetProperty(a => a.PendingSignInStep, "enroll"), ct));
            var result = await enrollment.ConfirmAsync(admin, Code(host, secret), nonce, default);
            Assert.Equal(CredentialOutcome.Succeeded, result.Outcome);
        });

    [Fact]
    public async Task Site_15_a_plain_sign_out_renews_the_security_stamp_only()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var before = await TokenWorld.RowAsync(host.Services, admin);
        var (scope, http) = await OwnAsync(host, admin);
        await using (scope)
        {
            await scope.ServiceProvider.GetRequiredService<AdminSignInService>().SignOutAsync(http);
        }

        var after = await TokenWorld.RowAsync(host.Services, admin);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.Equal(before.TokenStamp, after.TokenStamp);
    }

    [Fact]
    public Task A_display_name_change_changes_no_stamp() =>
        AssertNoStampChangeAsync(async (host, admin) =>
        {
            var (scope, http) = await OwnAsync(host, admin);
            await using (scope)
            {
                await scope.ServiceProvider.GetRequiredService<AdminProfileService>().ChangeDisplayNameAsync(http, "Ada Lovelace", default);
            }
        });

    [Fact]
    public Task An_unlock_changes_no_stamp() =>
        AssertNoStampChangeAsync((host, admin) => ManageAsync(host, (s, version) => s.UnlockAsync(admin, version), admin));

    [Fact]
    public Task End_other_sessions_on_the_sessions_page_changes_no_stamp() =>
        AssertNoStampChangeAsync(async (host, admin) =>
        {
            await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, admin));
            await scope.ServiceProvider.GetRequiredService<IAdminSessionService>().RevokeAllAsync();
        });

    [Fact]
    public Task CLI_unlock_changes_no_stamp() =>
        AssertNoStampChangeAsync((host, admin) => CliAsync(host, admin, "unlock"));

    [Fact]
    public async Task A_token_principal_gets_no_export_ticket()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);
        var principal = (await TokenWorld.AuthAsync(host, issued.Token)).Principal!;
        var tickets = new AdminEntityExportTickets(time);

        Assert.Null(tickets.Create("products", principal, new AdminEntityQuery()));
        Assert.NotNull(tickets.Create("products", await TokenWorld.CookieAsync(host.Services, admin), new AdminEntityQuery()));
    }

    [Fact]
    public async Task A_new_admin_gets_a_token_stamp_at_insert()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var input = new CliInput(n => n == AdminAccountCommands.SuperAdminPasswordVariable ? TokenWorld.Password : null, TextReader.Null, isInputRedirected: true, () => throw new InvalidOperationException("No terminal."));

        Assert.Equal(0, await AdminKitCommandRunner.RunAsync(host.Services, ["admin-kit", "create-superadmin", "--email", "root@example.com"], TextWriter.Null, TextWriter.Null, default, input));

        await using var db = await host.Services.GetRequiredService<AdminKit.Data.AdminDbContextFactory>().CreateAsync();
        Assert.NotNull(await db.Admins.Where(a => a.Email == "root@example.com").Select(a => a.TokenStamp).SingleAsync());
    }

    private static async Task AssertRenewedAsync(Func<McpHost, Guid, Task> act, Func<McpHost, Guid, Task>? arrange = null)
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        if (arrange is not null)
        {
            await arrange(host, admin);
        }

        var before = await TokenWorld.RowAsync(host.Services, admin);
        await act(host, admin);

        var after = await TokenWorld.RowAsync(host.Services, admin);
        Assert.NotNull(after.TokenStamp);
        Assert.NotEqual(before.TokenStamp, after.TokenStamp);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
    }

    private static async Task AssertNoStampChangeAsync(Func<McpHost, Guid, Task> act)
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var before = await TokenWorld.RowAsync(host.Services, admin);

        await act(host, admin);

        var after = await TokenWorld.RowAsync(host.Services, admin);
        Assert.Equal(before.TokenStamp, after.TokenStamp);
        Assert.Equal(before.SecurityStamp, after.SecurityStamp);
    }

    // A scope and a request of the admin's own cookie session.
    internal static async Task<(AsyncServiceScope Scope, HttpContext Http)> OwnAsync(McpHost host, Guid admin)
    {
        ClaimsPrincipal user = await TokenWorld.CookieAsync(host.Services, admin);
        var scope = TokenWorld.Scope(host.Services, user);
        return (scope, TokenWorld.Http(scope, user));
    }

    // An action of a SuperAdmin on the admin, with the admin's current version.
    internal static async Task ManageAsync(McpHost host, Func<IAdminManagementService, int, Task> action, Guid admin)
    {
        var super = await TokenWorld.SuperAdminAsync(host.Services);
        await using var scope = TokenWorld.Scope(host.Services, await TokenWorld.CookieAsync(host.Services, super));
        await action(scope.ServiceProvider.GetRequiredService<IAdminManagementService>(), (await TokenWorld.RowAsync(host.Services, admin)).Version);
    }

    internal static async Task CliAsync(McpHost host, Guid admin, string command)
    {
        var email = (await TokenWorld.RowAsync(host.Services, admin)).Email;
        var input = new CliInput(n => n == AdminAccountCommands.ResetPasswordVariable ? NewPassword : null, TextReader.Null, isInputRedirected: true, () => throw new InvalidOperationException("No terminal."));
        using var error = new StringWriter();
        var code = await AdminKitCommandRunner.RunAsync(host.Services, ["admin-kit", command, "--email", email], TextWriter.Null, error, default, input);
        Assert.True(code == 0, error.ToString());
    }

    private static async Task<byte[]> EnableTotpAsync(McpHost host, Guid admin)
    {
        var secret = RandomNumberGenerator.GetBytes(AdminTotp.SecretBytes);
        var protectedSecret = host.Services.GetRequiredService<AdminTotpSecretProtector>().Protect(secret);
        await TokenWorld.InUnitAsync(host.Services, (db, ct) => db.Admins.Where(a => a.Id == admin)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.TotpSecret, protectedSecret).SetProperty(a => a.MfaEnabled, true), ct));
        return secret;
    }

    private static string Code(McpHost host, byte[] secret) =>
        AdminTotp.ComputeCode(secret, AdminTotp.GetTimeStep(host.Services.GetRequiredService<TimeProvider>().GetUtcNow())).ToString("D6", CultureInfo.InvariantCulture);
}
