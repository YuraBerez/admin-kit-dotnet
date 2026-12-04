using AdminKit.Accounts;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.IntegrationTests.Roles;

namespace AdminKit.IntegrationTests.Accounts;

/// <summary><see cref="IAdminManagementService"/> on a real database: rules A1 to A6, the stamp, the audit entries and invitations.</summary>
public sealed class AdminManagementTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Deactivate_ends_the_sessions_and_writes_an_audit_entry_in_the_same_unit()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = await ManagerAsync(host);
        using var scope = host.As(superAdmin);

        await scope.Admins.DeactivateAsync(target, 1);

        Assert.True(await host.ScalarAsync<bool>($"SELECT NOT is_active AND deactivated_at IS NOT NULL AND security_stamp <> 'stamp' FROM admin.admins WHERE id = '{target}'"));
        Assert.Equal(superAdmin.ToString(), await AuditActorAsync(host, "admins.deactivate", target));
        Assert.Equal(AdminAccountStatus.Deactivated, (await scope.Admins.GetAsync(target))!.Status);
    }

    [Fact]
    public async Task Reactivate_clears_the_lockout_and_renews_the_stamp()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = await ManagerAsync(host);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admins SET is_active = false, access_failed_count = 5, lockout_end = now() + interval '1 hour' WHERE id = @p0", target);
        using var scope = host.As(superAdmin);

        await scope.Admins.ReactivateAsync(target, 1);

        Assert.True(await host.ScalarAsync<bool>($"SELECT is_active AND access_failed_count = 0 AND lockout_end IS NULL AND security_stamp <> 'stamp' FROM admin.admins WHERE id = '{target}'"));
    }

    [Fact]
    public async Task Delete_removes_the_admin_with_its_roles_and_keeps_its_invitations_without_an_inviter()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var other = await RoleRows.SuperAdminAsync(host.Db);
        using (var otherScope = host.As(other))
        {
            await otherScope.Admins.InviteAsync("new@example.com", new HashSet<Guid> { AdminBuiltInRoleIds.Manager });
        }

        using var scope = host.As(superAdmin);
        await scope.Admins.DeleteAsync(other, 1);

        Assert.Equal(0L, await host.CountAsync($"SELECT count(*) FROM admin.admins WHERE id = '{other}'"));
        Assert.Equal(0L, await host.CountAsync($"SELECT count(*) FROM admin.admin_roles WHERE admin_id = '{other}'"));
        Assert.Equal(1L, await host.CountAsync("SELECT count(*) FROM admin.admin_invitations WHERE created_by IS NULL"));
        Assert.Equal(superAdmin.ToString(), await AuditActorAsync(host, "admins.delete", other));
    }

    [Fact]
    public async Task An_admin_cannot_deactivate_or_delete_the_own_account()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(superAdmin);
        var before = await host.SnapshotAsync();

        var deactivate = await Assert.ThrowsAsync<AdminAccountException>(() => scope.Admins.DeactivateAsync(superAdmin, 1));
        var delete = await Assert.ThrowsAsync<AdminAccountException>(() => scope.Admins.DeleteAsync(superAdmin, 1));

        Assert.Equal((AdminAccountError.Self, AdminAccountError.Self), (deactivate.Error, delete.Error));
        Assert.Equal(before, await host.SnapshotAsync());
        Assert.False((await scope.Admins.GetAsync(superAdmin))!.Status != AdminAccountStatus.Active);
    }

    [Fact]
    public async Task Two_super_admins_that_deactivate_each_other_in_parallel_leave_exactly_one_active()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        for (var round = 0; round < 5; round++)
        {
            var a = await RoleRows.SuperAdminAsync(host.Db);
            var b = await RoleRows.SuperAdminAsync(host.Db);
            await Sql.ExecAsync(host.Db, "UPDATE admin.admins SET is_active = false WHERE id NOT IN (@p0, @p1)", a, b);
            using var scopeA = host.As(a);
            using var scopeB = host.As(b);

            var results = await Task.WhenAll(
                Capture(() => scopeA.Admins.DeactivateAsync(b, 1)),
                Capture(() => scopeB.Admins.DeactivateAsync(a, 1)));

            Assert.Equal(1L, await host.CountAsync($"SELECT count(*) FROM admin.admins WHERE is_active AND id IN ('{a}', '{b}')"));
            Assert.Single(results, r => r is null);
            Assert.Single(results, r => r is AdminAccountException { Error: AdminAccountError.LastSuperAdmin } or AdminForbiddenException);
        }
    }

    [Fact]
    public async Task A_stale_version_changes_nothing()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = await ManagerAsync(host);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admins SET version = 2 WHERE id = @p0", target);
        using var scope = host.As(superAdmin);
        var before = await host.SnapshotAsync();

        foreach (var call in new Func<Task>[]
        {
            () => scope.Admins.DeactivateAsync(target, 1),
            () => scope.Admins.DeleteAsync(target, 1),
            () => scope.Admins.ResetMfaAsync(target, 1),
            () => scope.Admins.SignOutEverywhereAsync(target, 1),
            () => scope.Admins.CreatePasswordResetAsync(target, 1),
        })
        {
            Assert.Equal(AdminAccountError.Concurrency, (await Assert.ThrowsAsync<AdminAccountException>(call)).Error);
        }

        Assert.Equal(before, await host.SnapshotAsync());
        Assert.Equal(0L, await host.CountAsync("SELECT count(*) FROM admin.admin_tokens"));
    }

    [Fact]
    public async Task Every_call_needs_admins_manage_with_an_mfa_session()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var manager = await ManagerAsync(host);
        var before = await host.SnapshotAsync();

        using (var noMfa = host.As(superAdmin, mfa: false))
        {
            foreach (var call in Calls(noMfa, manager))
            {
                Assert.Equal(AdminForbiddenReason.MfaRequired, (await Assert.ThrowsAsync<AdminForbiddenException>(call)).Reason);
            }
        }

        using (var managerScope = host.As(manager))
        {
            foreach (var call in Calls(managerScope, superAdmin))
            {
                Assert.Equal(AdminForbiddenReason.MissingPermission, (await Assert.ThrowsAsync<AdminForbiddenException>(call)).Reason);
            }
        }

        Assert.Equal(before, await host.SnapshotAsync());
    }

    [Fact]
    public async Task A3_an_admin_with_admins_manage_cannot_act_on_a_stronger_admin()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        await RoleRows.SuperAdminAsync(host.Db);
        var caller = await RoleRows.AdminWithAsync(host.Db, AdminKitPermissions.AdminsManage);
        var stronger = await RoleRows.AdminWithAsync(host.Db, AdminKitPermissions.AdminsManage, AdminKitPermissions.RolesManage);
        using var scope = host.As(caller);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.Admins.DeactivateAsync(stronger, 1));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.Admins.CreatePasswordResetAsync(stronger, 1));
        Assert.True(await host.ScalarAsync<bool>($"SELECT is_active FROM admin.admins WHERE id = '{stronger}'"));
    }

    [Fact]
    public async Task Reset_mfa_removes_the_authenticator_and_the_recovery_codes()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = await ManagerAsync(host);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admins SET mfa_enabled = true, totp_secret = '\\x01', totp_last_time_step = 5 WHERE id = @p0", target);
        await Sql.ExecAsync(host.Db, "INSERT INTO admin.admin_recovery_codes (id, admin_id, code_hash, created_at) VALUES (gen_random_uuid(), @p0, '\\x02', now())", target);
        using var scope = host.As(superAdmin);

        await scope.Admins.ResetMfaAsync(target, 1);

        Assert.True(await host.ScalarAsync<bool>($"SELECT NOT mfa_enabled AND totp_secret IS NULL AND totp_last_time_step IS NULL AND security_stamp <> 'stamp' FROM admin.admins WHERE id = '{target}'"));
        Assert.Equal(0L, await host.CountAsync($"SELECT count(*) FROM admin.admin_recovery_codes WHERE admin_id = '{target}'"));
        Assert.Equal(superAdmin.ToString(), await AuditActorAsync(host, "admins.mfa.reset", target));
    }

    [Fact]
    public async Task A_new_password_reset_link_ends_the_sessions_and_the_earlier_link()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = await ManagerAsync(host);
        using var scope = host.As(superAdmin);

        var first = await scope.Admins.CreatePasswordResetAsync(target, 1);
        var version = (await scope.Admins.GetAsync(target))!.Version;
        var second = await scope.Admins.CreatePasswordResetAsync(target, version);

        Assert.Null(await scope.Links.FindPasswordResetAsync(first.Token, default));
        Assert.Equal(target.ToString("N") + "@example.com", await scope.Links.FindPasswordResetAsync(second.Token, default));
        Assert.NotEqual("stamp", await host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{target}'"));
        Assert.Equal(0L, await host.CountAsync($"SELECT count(*) FROM admin.admin_tokens WHERE token_hash = sha256(convert_to('{second.Token}', 'UTF8')) AND used_at IS NOT NULL"));
        Assert.Equal(2L, await host.CountAsync("SELECT count(*) FROM admin.audit_entries WHERE action = 'admins.password.reset_link'"));
    }

    [Fact]
    public async Task An_invitation_for_an_admin_email_is_refused_and_a_new_one_revokes_the_open_one()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var manager = await ManagerAsync(host);
        using var scope = host.As(superAdmin);
        var roles = new HashSet<Guid> { AdminBuiltInRoleIds.Manager };

        var taken = await Assert.ThrowsAsync<AdminAccountException>(() => scope.Admins.InviteAsync(manager.ToString("N") + "@EXAMPLE.com", roles));
        var invalid = await Assert.ThrowsAsync<AdminAccountException>(() => scope.Admins.InviteAsync("not an email", roles));
        var first = await scope.Admins.InviteAsync("new@example.com", roles);
        var second = await scope.Admins.InviteAsync(" New@Example.com ", roles);

        Assert.Equal((AdminAccountError.EmailTaken, AdminAccountError.EmailInvalid), (taken.Error, invalid.Error));
        Assert.Null(await scope.Links.FindInvitationAsync(first.Token, default));
        Assert.Equal("New@Example.com", await scope.Links.FindInvitationAsync(second.Token, default));
        var open = Assert.Single((await scope.Admins.ListAsync()).Invitations);
        Assert.Equal(["Manager"], open.Roles);
        Assert.Equal(1L, await host.CountAsync($"SELECT count(*) FROM admin.admin_invitations WHERE token_hash = sha256(convert_to('{first.Token}', 'UTF8')) AND revoked_at IS NOT NULL AND revoked_by = '{superAdmin}'"));
    }

    [Fact]
    public async Task Revoke_closes_the_invitation_once()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(superAdmin);
        var token = await scope.Admins.InviteAsync("new@example.com", new HashSet<Guid>());
        var id = Assert.Single((await scope.Admins.ListAsync()).Invitations).Id;

        await scope.Admins.RevokeInvitationAsync(id);

        Assert.Null(await scope.Links.FindInvitationAsync(token.Token, default));
        Assert.Equal(AdminAccountError.InvitationNotFound, (await Assert.ThrowsAsync<AdminAccountException>(() => scope.Admins.RevokeInvitationAsync(id))).Error);
        Assert.Equal(AdminLinkOutcome.Invalid, (await AcceptAsync(host, token.Token)).Outcome);
    }

    [Fact]
    public async Task The_list_shows_status_roles_and_mfa()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var locked = await ManagerAsync(host);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admins SET lockout_end = now() + interval '1 hour', mfa_enabled = true WHERE id = @p0", locked);
        using var scope = host.As(superAdmin);

        var list = await scope.Admins.ListAsync();

        var row = Assert.Single(list.Admins, a => a.Id == locked);
        Assert.Equal((AdminAccountStatus.Locked, true), (row.Status, row.MfaEnabled));
        Assert.Equal(["Manager"], row.Roles);
        Assert.True((await scope.Admins.GetAsync(superAdmin))!.IsSelf);
        Assert.Null(await scope.Admins.GetAsync(Guid.NewGuid()));
    }

    internal static async Task<AdminLinkResult> AcceptAsync(RoleHost host, string token, string password = "correct horse battery staple")
    {
        using var anonymous = host.Anonymous();
        return await anonymous.Links.AcceptInvitationAsync(token, "New Admin", password, default);
    }

    private static async Task<Guid> ManagerAsync(RoleHost host)
    {
        var id = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, id, AdminBuiltInRoleIds.Manager);
        return id;
    }

    private static Task<string> AuditActorAsync(RoleHost host, string action, Guid target) =>
        host.ScalarAsync<string>($"SELECT actor_id FROM admin.audit_entries WHERE action = '{action}' AND target_id = '{target}' AND outcome = 'succeeded'");

    private static IEnumerable<Func<Task>> Calls(AdminScope scope, Guid target) =>
    [
        () => scope.Admins.ListAsync(),
        () => scope.Admins.GetAsync(target),
        () => scope.Admins.DeactivateAsync(target, 1),
        () => scope.Admins.ReactivateAsync(target, 1),
        () => scope.Admins.DeleteAsync(target, 1),
        () => scope.Admins.UnlockAsync(target, 1),
        () => scope.Admins.ResetMfaAsync(target, 1),
        () => scope.Admins.SignOutEverywhereAsync(target, 1),
        () => scope.Admins.CreatePasswordResetAsync(target, 1),
        () => scope.Admins.InviteAsync("x@example.com", new HashSet<Guid>()),
        () => scope.Admins.RevokeInvitationAsync(Guid.NewGuid()),
    ];

    private static async Task<Exception?> Capture(Func<Task> call)
    {
        try
        {
            await call();
            return null;
        }
        catch (Exception ex) when (ex is AdminAccountException or AdminForbiddenException)
        {
            return ex;
        }
    }
}
