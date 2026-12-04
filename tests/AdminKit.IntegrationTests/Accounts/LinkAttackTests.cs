using AdminKit.Accounts;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.IntegrationTests.Roles;

namespace AdminKit.IntegrationTests.Accounts;

/// <summary>Attack and failure cases of the one-time links: invitations, password reset links and the setup token.</summary>
public sealed class LinkAttackTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Password = "correct horse battery staple";

    [Fact]
    public async Task An_invitation_creates_the_admin_with_its_roles_once()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var (inviter, token) = await InviteAsync(host);

        var first = await AdminManagementTests.AcceptAsync(host, token);
        var again = await AdminManagementTests.AcceptAsync(host, token);

        Assert.Equal((AdminLinkOutcome.Succeeded, AdminLinkOutcome.Invalid), (first.Outcome, again.Outcome));
        Assert.Equal([AdminBuiltInRoleIds.Manager], await host.RolesOfAsync(first.AdminId!.Value));
        Assert.True(await host.ScalarAsync<bool>($"SELECT is_active AND NOT mfa_enabled AND display_name = 'New Admin' AND created_by = '{inviter}' FROM admin.admins WHERE id = '{first.AdminId}'"));
        Assert.Equal(1L, await host.CountAsync("SELECT count(*) FROM admin.audit_entries WHERE action = 'admins.invite.accept' AND outcome = 'succeeded'"));
        Assert.Equal(1L, await host.CountAsync("SELECT count(*) FROM admin.audit_entries WHERE action = 'admins.invite.accept' AND outcome = 'failed' AND reason = 'accepted'"));
    }

    [Fact]
    public async Task A_guessed_expired_or_revoked_token_creates_no_admin()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var (_, expired) = await InviteAsync(host, "expired@example.com");
        await Sql.ExecAsync(host.Db, "UPDATE admin.admin_invitations SET expires_at = now() - interval '1 minute' WHERE email = 'expired@example.com'");
        var (_, revoked) = await InviteAsync(host, "revoked@example.com");
        await Sql.ExecAsync(host.Db, "UPDATE admin.admin_invitations SET revoked_at = now() WHERE email = 'revoked@example.com'");
        var admins = await host.CountAsync("SELECT count(*) FROM admin.admins");

        foreach (var token in new[] { expired, revoked, NewToken(), expired[..^1], string.Empty, new string('a', 500) })
        {
            using var anonymous = host.Anonymous();
            Assert.Null(await anonymous.Links.FindInvitationAsync(token, default));
            Assert.Equal(AdminLinkOutcome.Invalid, (await AdminManagementTests.AcceptAsync(host, token)).Outcome);
        }

        Assert.Equal(admins, await host.CountAsync("SELECT count(*) FROM admin.admins"));
    }

    [Fact]
    public async Task Parallel_accepts_of_one_invitation_create_one_admin()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var (_, token) = await InviteAsync(host);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AdminManagementTests.AcceptAsync(host, token)));

        Assert.Single(results, r => r.Outcome == AdminLinkOutcome.Succeeded);
        Assert.Equal(1L, await host.CountAsync("SELECT count(*) FROM admin.admins WHERE normalized_email = 'NEW@EXAMPLE.COM'"));
    }

    [Theory]
    [InlineData("deactivated")]
    [InlineData("demoted")]
    [InlineData("deleted")]
    public async Task The_inviter_is_checked_again_at_accept(string change)
    {
        using var host = await RoleHost.CreateAsync(postgres);
        await RoleRows.SuperAdminAsync(host.Db);
        var (inviter, token) = await InviteAsync(host);
        await Sql.ExecAsync(host.Db, change switch
        {
            "deactivated" => "UPDATE admin.admins SET is_active = false WHERE id = @p0",
            "demoted" => "DELETE FROM admin.admin_roles WHERE admin_id = @p0",
            _ => "DELETE FROM admin.admins WHERE id = @p0",
        }, inviter);

        var result = await AdminManagementTests.AcceptAsync(host, token);

        Assert.Equal(AdminLinkOutcome.Invalid, result.Outcome);
        Assert.Equal(0L, await host.CountAsync("SELECT count(*) FROM admin.admins WHERE normalized_email = 'NEW@EXAMPLE.COM'"));
        Assert.Equal(1L, await host.CountAsync("SELECT count(*) FROM admin.audit_entries WHERE action = 'admins.invite.accept' AND outcome = 'failed' AND reason = 'inviter'"));
    }

    [Fact]
    public async Task An_email_that_became_an_admin_after_the_invitation_is_refused()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var (_, token) = await InviteAsync(host);
        await Sql.ExecAsync(host.Db, """
            INSERT INTO admin.admins (id, email, normalized_email, display_name, password_hash, password_changed_at, security_stamp,
                mfa_enabled, access_failed_count, is_active, created_at, created_by, version)
            VALUES (gen_random_uuid(), 'new@example.com', 'NEW@EXAMPLE.COM', 'Other', 'x', now(), 's', false, 0, true, now(), 'system:test', 1)
            """);

        Assert.Equal(AdminLinkOutcome.Invalid, (await AdminManagementTests.AcceptAsync(host, token)).Outcome);
    }

    [Fact]
    public async Task A_password_that_breaks_a_rule_keeps_the_invitation_valid()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var (_, token) = await InviteAsync(host);

        var weak = await AdminManagementTests.AcceptAsync(host, token, "short");
        var same = await AdminManagementTests.AcceptAsync(host, token, "NEW@example.com");
        var good = await AdminManagementTests.AcceptAsync(host, token);

        Assert.Equal((AdminLinkOutcome.PasswordProblem, AdminPasswordProblem.TooShort), (weak.Outcome, weak.Problem!.Value));
        Assert.Equal(AdminPasswordProblem.SameAsAccount, same.Problem);
        Assert.Equal(AdminLinkOutcome.Succeeded, good.Outcome);
    }

    [Fact]
    public async Task A_reset_link_sets_the_password_once_clears_the_lockout_and_ends_the_sessions()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, target, AdminBuiltInRoleIds.Manager);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admins SET lockout_end = now() + interval '1 hour', access_failed_count = 5 WHERE id = @p0", target);
        string token;
        using (var scope = host.As(superAdmin))
        {
            token = (await scope.Admins.CreatePasswordResetAsync(target, 1)).Token;
        }

        var stamp = await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{target}'");
        using var anonymous = host.Anonymous();
        var weak = await anonymous.Links.ResetPasswordAsync(token, "short", default);
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var parallel = host.Anonymous();
            return await parallel.Links.ResetPasswordAsync(token, Password, default);
        }));

        Assert.Equal(AdminLinkOutcome.PasswordProblem, weak.Outcome);
        Assert.Single(results, r => r.Outcome == AdminLinkOutcome.Succeeded);
        Assert.All(results.Where(r => r.Outcome != AdminLinkOutcome.Succeeded), r => Assert.Equal(AdminLinkOutcome.Invalid, r.Outcome));
        Assert.True(await host.ScalarAsync<bool>($"SELECT access_failed_count = 0 AND lockout_end IS NULL AND password_hash <> 'not-a-hash' AND security_stamp <> '{stamp}' FROM admin.admins WHERE id = '{target}'"));
        Assert.Null(await anonymous.Links.FindPasswordResetAsync(token, default));
        Assert.Equal(target.ToString(), await host.ScalarAsync<string>("SELECT actor_id FROM admin.audit_entries WHERE action = 'admins.password.reset'"));
    }

    [Fact]
    public async Task An_expired_reset_link_or_an_invitation_token_is_not_a_reset_link()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var (_, invitation) = await InviteAsync(host);
        var token = NewToken();
        await InsertTokenAsync(host, "password_reset", token, expired: true, adminId: await host.ScalarAsync<Guid>("SELECT id FROM admin.admins LIMIT 1"));
        using var anonymous = host.Anonymous();

        Assert.Equal(AdminLinkOutcome.Invalid, (await anonymous.Links.ResetPasswordAsync(token, Password, default)).Outcome);
        Assert.Equal(AdminLinkOutcome.Invalid, (await anonymous.Links.ResetPasswordAsync(invitation, Password, default)).Outcome);
    }

    [Fact]
    public async Task Setup_creates_one_super_admin_with_a_valid_token_also_for_parallel_requests()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var tokens = new[] { NewToken(), NewToken(), NewToken() };
        foreach (var token in tokens)
        {
            await InsertTokenAsync(host, "setup", token);
        }

        var expired = NewToken();
        await InsertTokenAsync(host, "setup", expired, expired: true);
        using (var check = host.Anonymous())
        {
            Assert.True(await check.Links.IsSetupAvailableAsync(default));
            Assert.Equal(AdminLinkOutcome.Invalid, (await check.Links.CompleteSetupAsync(expired, "first@example.com", "First", Password, default)).Outcome);
            Assert.Equal(AdminLinkOutcome.Invalid, (await check.Links.CompleteSetupAsync(NewToken(), "first@example.com", "First", Password, default)).Outcome);
        }

        var results = await Task.WhenAll(tokens.Select(async (token, i) =>
        {
            using var scope = host.Anonymous();
            return await scope.Links.CompleteSetupAsync(token, $"first{i}@example.com", "First", Password, default);
        }));

        var created = Assert.Single(results, r => r.Outcome == AdminLinkOutcome.Succeeded);
        Assert.All(results.Where(r => r != created), r => Assert.Equal(AdminLinkOutcome.NotAvailable, r.Outcome));
        Assert.Equal([AdminBuiltInRoleIds.SuperAdmin], await host.RolesOfAsync(created.AdminId!.Value));
        Assert.Equal(1L, await host.CountAsync("SELECT count(*) FROM admin.admins"));
        using var after = host.Anonymous();
        Assert.False(await after.Links.IsSetupAvailableAsync(default));
        Assert.Equal("system:setup", await host.ScalarAsync<string>("SELECT actor_id FROM admin.audit_entries WHERE action = 'setup.complete'"));
    }

    [Fact]
    public async Task A_used_setup_token_does_not_work_again_when_the_super_admin_is_gone()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var token = NewToken();
        await InsertTokenAsync(host, "setup", token);
        using var scope = host.Anonymous();
        var created = await scope.Links.CompleteSetupAsync(token, "first@example.com", "First", Password, default);
        await RoleRows.DeactivateAsync(host.Db, created.AdminId!.Value);

        Assert.Equal(AdminLinkOutcome.Invalid, (await scope.Links.CompleteSetupAsync(token, "second@example.com", "Second", Password, default)).Outcome);
    }

    private static async Task<(Guid Inviter, string Token)> InviteAsync(RoleHost host, string email = "new@example.com")
    {
        var inviter = await host.ScalarAsync<Guid?>("SELECT a.admin_id FROM admin.admin_roles a JOIN admin.admins m ON m.id = a.admin_id WHERE a.role_id = '" + AdminBuiltInRoleIds.SuperAdmin + "' AND m.is_active LIMIT 1")
            ?? await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(inviter);
        return (inviter, (await scope.Admins.InviteAsync(email, new HashSet<Guid> { AdminBuiltInRoleIds.Manager })).Token);
    }

    private static string NewToken() => AdminSecrets.CreateToken().Token;

    private static Task InsertTokenAsync(RoleHost host, string purpose, string token, bool expired = false, Guid? adminId = null) =>
        Sql.ExecAsync(host.Db, $"""
            INSERT INTO admin.admin_tokens (id, purpose, admin_id, token_hash, created_at, created_by, expires_at)
            VALUES (gen_random_uuid(), @p0, {(adminId is null ? "NULL" : $"'{adminId}'")}, @p1, now(), 'system:test', now() + interval '{(expired ? "-1" : "1")} hour')
            """, purpose, AdminSecrets.HashToken(token));
}
