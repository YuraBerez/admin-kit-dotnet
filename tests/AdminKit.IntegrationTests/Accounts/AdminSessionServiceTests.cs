using AdminKit.Accounts;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.IntegrationTests.Roles;
using AdminKit.Security;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Accounts;

/// <summary><see cref="IAdminSessionService"/> on a real database: the list, the forced sign-out, the rules and the audit entries.</summary>
public sealed class AdminSessionServiceTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_own_list_shows_the_active_sessions_and_marks_the_current_one()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var admin = await RoleRows.AdminWithAsync(host.Db);
        var current = await AddSessionAsync(host, admin);
        var other = await AddSessionAsync(host, admin, device: "Firefox on Windows", ip: "203.0.113.0");
        await AddSessionAsync(host, admin, revoked: true);
        await AddSessionAsync(host, admin, expired: true);
        await AddSessionAsync(host, admin, stamp: "an-old-stamp");
        await AddSessionAsync(host, await RoleRows.AdminWithAsync(host.Db));
        using var scope = host.As(admin, mfa: false, sessionId: current);

        var list = await scope.Sessions.ListAsync();

        Assert.Equal(2, list.Count);
        Assert.Equal(current, Assert.Single(list, s => s.IsCurrent).Id);
        var row = Assert.Single(list, s => s.Id == other);
        Assert.Equal(("Firefox on Windows", "203.0.113.0"), (row.Device, row.Ip));
    }

    [Fact]
    public async Task A_session_that_was_idle_longer_than_the_idle_limit_is_not_listed()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var admin = await RoleRows.AdminWithAsync(host.Db);
        var session = await AddSessionAsync(host, admin);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admin_sessions SET last_seen_at = now() - interval '2 hours' WHERE id = @p0", session);
        using var scope = host.As(admin, mfa: false);

        Assert.Empty(await scope.Sessions.ListAsync());
    }

    [Fact]
    public async Task Another_admins_sessions_need_admins_manage_and_a_covering_permission_set()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var manager = await RoleRows.AdminWithAsync(host.Db, "admins.manage");
        var plain = await RoleRows.AdminWithAsync(host.Db);
        var session = await AddSessionAsync(host, superAdmin);
        using var asPlain = host.As(plain);
        using var asManager = host.As(manager);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => asPlain.Sessions.ListAsync(superAdmin));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => asPlain.Sessions.RevokeAsync(session));
        Assert.Single(await asManager.Sessions.ListAsync(superAdmin));

        // A3: the manager does not hold every permission of the SuperAdmin.
        await Assert.ThrowsAsync<AdminForbiddenException>(() => asManager.Sessions.RevokeAsync(session));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => asManager.Sessions.RevokeAllAsync(superAdmin));
        Assert.Equal(0L, await host.CountAsync("SELECT count(*) FROM admin.admin_sessions WHERE revoked_at IS NOT NULL"));
    }

    [Fact]
    public async Task A_password_only_session_cannot_end_a_session_of_another_admin()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = await RoleRows.AdminWithAsync(host.Db);
        var session = await AddSessionAsync(host, target);
        using var scope = host.As(superAdmin, mfa: false);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.Sessions.RevokeAsync(session));
    }

    [Fact]
    public async Task Revoke_ends_one_session_forgets_it_and_writes_an_audit_entry()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = await RoleRows.AdminWithAsync(host.Db);
        var keep = await AddSessionAsync(host, target);
        var end = await AddSessionAsync(host, target);
        var registry = host.Host.Services.GetRequiredService<IAdminSessionRegistry>();
        Assert.True(await registry.IsActiveAsync(end, target, default));
        using var scope = host.As(superAdmin);

        await scope.Sessions.RevokeAsync(end);

        Assert.False(await registry.IsActiveAsync(end, target, default));
        Assert.True(await registry.IsActiveAsync(keep, target, default));
        Assert.Equal(superAdmin.ToString(), await host.ScalarAsync<string>($"SELECT revoked_by FROM admin.admin_sessions WHERE id = '{end}'"));
        Assert.Equal(superAdmin.ToString(), await host.ScalarAsync<string>($"SELECT actor_id FROM admin.audit_entries WHERE action = 'admins.session.revoke' AND target_type = 'admin' AND target_id = '{target}'"));
        Assert.Contains(end.ToString(), await host.ScalarAsync<string>($"SELECT after::text FROM admin.audit_entries WHERE action = 'admins.session.revoke' AND target_id = '{target}'"));
        var error = await Assert.ThrowsAsync<AdminAccountException>(() => scope.Sessions.RevokeAsync(end));
        Assert.Equal(AdminAccountError.SessionNotFound, error.Error);
    }

    [Fact]
    public async Task The_current_session_cannot_be_ended_from_the_list()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var admin = await RoleRows.AdminWithAsync(host.Db);
        var current = await AddSessionAsync(host, admin);
        using var scope = host.As(admin, mfa: false, sessionId: current);

        var error = await Assert.ThrowsAsync<AdminAccountException>(() => scope.Sessions.RevokeAsync(current));

        Assert.Equal(AdminAccountError.CurrentSession, error.Error);
        Assert.Equal(0L, await host.CountAsync("SELECT count(*) FROM admin.admin_sessions WHERE revoked_at IS NOT NULL"));
    }

    [Fact]
    public async Task Revoke_all_for_the_own_account_keeps_the_current_session()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var admin = await RoleRows.AdminWithAsync(host.Db);
        var current = await AddSessionAsync(host, admin);
        var a = await AddSessionAsync(host, admin);
        var b = await AddSessionAsync(host, admin);
        using var scope = host.As(admin, mfa: false, sessionId: current);

        var count = await scope.Sessions.RevokeAllAsync();

        Assert.Equal(2, count);
        Assert.Equal([current], (await scope.Sessions.ListAsync()).Select(s => s.Id));
        Assert.Equal(1L, await host.CountAsync($"SELECT count(*) FROM admin.audit_entries WHERE action = 'admins.session.revoke_all' AND target_id = '{admin}'"));
        Assert.Equal(0, await scope.Sessions.RevokeAllAsync());
        Assert.Equal(1L, await host.CountAsync("SELECT count(*) FROM admin.audit_entries WHERE action = 'admins.session.revoke_all'"));
        Assert.NotEqual(a, b);
    }

    [Fact]
    public async Task Revoke_all_for_another_admin_ends_every_session()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = await RoleRows.AdminWithAsync(host.Db);
        await AddSessionAsync(host, target);
        await AddSessionAsync(host, target);
        using var scope = host.As(superAdmin);

        Assert.Equal(2, await scope.Sessions.RevokeAllAsync(target));
        Assert.Empty(await scope.Sessions.ListAsync(target));
    }

    [Fact]
    public async Task An_anonymous_caller_is_refused()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.Anonymous();

        await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.Sessions.ListAsync());
    }

    [Fact]
    public async Task A_sign_in_removes_old_ended_rows_of_the_admin_and_deleting_the_admin_removes_its_sessions()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var admin = await RoleRows.AdminWithAsync(host.Db);
        var oldRevoked = await AddSessionAsync(host, admin, revoked: true);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admin_sessions SET revoked_at = now() - interval '3 days' WHERE id = @p0", oldRevoked);
        var registry = host.Host.Services.GetRequiredService<IAdminSessionRegistry>();

        await registry.StartAsync(new AdminSessionStart(Guid.CreateVersion7(), admin, "stamp", "Chrome on macOS", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(8)), default);

        Assert.Equal(1L, await host.CountAsync($"SELECT count(*) FROM admin.admin_sessions WHERE admin_id = '{admin}'"));
        await Sql.ExecAsync(host.Db, "DELETE FROM admin.admins WHERE id = @p0", admin);
        Assert.Equal(0L, await host.CountAsync("SELECT count(*) FROM admin.admin_sessions"));
    }

    private static async Task<Guid> AddSessionAsync(RoleHost host, Guid adminId, string device = "Chrome on macOS", string? ip = null, bool revoked = false, bool expired = false, string stamp = "stamp")
    {
        var id = Guid.CreateVersion7();
        await Sql.ExecAsync(
            host.Db,
            """
            INSERT INTO admin.admin_sessions (id, admin_id, security_stamp, created_at, last_seen_at, expires_at, device, ip_summary, revoked_at)
            VALUES (@p0, @p1, @p2, now(), now(),
                CASE WHEN @p3 THEN now() - interval '1 minute' ELSE now() + interval '8 hours' END, @p4, @p5,
                CASE WHEN @p6 THEN now() ELSE NULL END)
            """,
            id, adminId, stamp, expired, device, ip ?? (object)DBNull.Value, revoked);
        return id;
    }
}
