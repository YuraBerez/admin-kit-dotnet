using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Roles;
using AdminKit.TestModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Roles;

/// <summary><see cref="IAdminRoleAssignmentService"/>: assignment, the stamp, the last SuperAdmin and invitations.</summary>
public sealed class RoleAssignmentTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Read = TestModulePermissions.Read;

    [Fact]
    public async Task SetRoles_changes_the_roles_renews_the_stamp_once_and_audits_the_role_names()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, target, AdminBuiltInRoleIds.Manager);
        var reader = await RoleRows.CreateCustomAsync(host.Db, Read);
        var stamp = await StampAsync(host, target);
        using var scope = host.As(superAdmin);

        await scope.Assignments.SetRolesAsync(target, Ids(AdminBuiltInRoleIds.Admin, reader), default);

        Assert.Equal(new[] { AdminBuiltInRoleIds.Admin, reader }.Order(), await host.RolesOfAsync(target));
        Assert.Equal(new[] { AdminBuiltInRoleIds.Admin, reader }.Order(), (await scope.Assignments.GetRolesAsync(target, default)).Order());
        Assert.Equal(1, host.Stamps.Count);
        Assert.NotEqual(stamp, await StampAsync(host, target));
        Assert.Equal(superAdmin.ToString(), await host.ScalarAsync<string>($"SELECT assigned_by FROM admin.admin_roles WHERE admin_id = '{target}' AND role_id = '{reader}'"));
        var audit = Assert.Single(host.Audit.Assignments);
        Assert.Equal((target, superAdmin.ToString()), (audit.AdminId, audit.Actor.Id));
        Assert.Equal([AdminBuiltInRoleIds.ManagerName], audit.Before);
        Assert.Equal(new[] { AdminBuiltInRoleIds.AdminName, (await host.ScalarAsync<string>($"SELECT name FROM admin.roles WHERE id = '{reader}'")) }.Order(StringComparer.Ordinal), audit.After);
    }

    [Fact]
    public async Task SetRoles_with_the_same_roles_writes_nothing()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, target, AdminBuiltInRoleIds.Manager);
        using var scope = host.As(superAdmin);
        var before = await host.SnapshotAsync();

        await scope.Assignments.SetRolesAsync(target, Ids(AdminBuiltInRoleIds.Manager), default);

        Assert.Equal(before, await host.SnapshotAsync());
        Assert.Equal(0, host.Stamps.Count);
        Assert.Empty(host.Audit.Assignments);
    }

    [Fact]
    public async Task SetRoles_rejects_an_unknown_admin_or_role()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.As(await RoleRows.SuperAdminAsync(host.Db));
        var target = Guid.NewGuid();
        await RoleRows.CreateAdminAsync(host.Db, target);

        var admin = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Assignments.SetRolesAsync(Guid.NewGuid(), Ids(AdminBuiltInRoleIds.Admin), default));
        var role = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Assignments.SetRolesAsync(target, Ids(Guid.NewGuid()), default));
        var invite = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Assignments.EnsureCanAssignAsync(Ids(Guid.NewGuid()), default));

        Assert.Equal(AdminRoleError.AdminNotFound, admin.Error);
        Assert.Equal(AdminRoleError.NotFound, role.Error);
        Assert.Equal(AdminRoleError.NotFound, invite.Error);
    }

    [Fact]
    public async Task An_assignment_in_an_outer_unit_that_fails_leaves_the_cache_and_raises_no_event()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = Guid.NewGuid();
        await RoleRows.CreateAdminAsync(host.Db, target);
        var reader = await RoleRows.CreateCustomAsync(host.Db, Read);
        using var scope = host.As(superAdmin);
        using var targetScope = host.As(target);
        Assert.False(await targetScope.Authorization.HasPermissionAsync(Read)); // cached: no permissions
        var events = new List<AdminRoleEvent>();
        host.Changes.Changed += (_, e) => events.Add(e);
        var generation = host.Cache.Generation;

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.UnitOfWork.ExecuteAsync<bool>(async ct =>
        {
            await scope.Assignments.SetRolesAsync(target, Ids(reader), ct);
            throw new InvalidOperationException("the outer work failed");
        }));

        Assert.Equal(generation, host.Cache.Generation);
        Assert.True(host.Cache.TryGet(target, out _));
        Assert.Empty(events);
        Assert.Empty(await host.RolesOfAsync(target));

        await scope.Assignments.SetRolesAsync(target, Ids(reader), default);

        Assert.False(host.Cache.TryGet(target, out _));
        var assigned = Assert.IsType<AdminRolesAssigned>(Assert.Single(events));
        Assert.Equal((target, reader), (assigned.AdminId, Assert.Single(assigned.Added)));
        Assert.Empty(assigned.Removed);
        Assert.True(await targetScope.Authorization.HasPermissionAsync(Read));
    }

    [Fact]
    public async Task E9_the_only_SuperAdmin_cannot_lose_the_role_and_with_two_it_works_once()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var first = await RoleRows.SuperAdminAsync(host.Db);
        using var firstScope = host.As(first);

        var self = await Assert.ThrowsAsync<AdminRoleException>(() => firstScope.Assignments.SetRolesAsync(first, Ids(AdminBuiltInRoleIds.Admin), default));
        Assert.Equal(AdminRoleError.LastSuperAdmin, self.Error);

        var second = await RoleRows.SuperAdminAsync(host.Db);
        await firstScope.Assignments.SetRolesAsync(second, Ids(AdminBuiltInRoleIds.Admin), default);
        var again = await Assert.ThrowsAsync<AdminRoleException>(() => firstScope.Assignments.SetRolesAsync(first, Ids(), default));

        Assert.Equal(AdminRoleError.LastSuperAdmin, again.Error);
        Assert.Equal(1, await host.CountAsync($"SELECT count(*) FROM admin.admin_roles WHERE role_id = '{AdminBuiltInRoleIds.SuperAdmin}'"));
    }

    [Fact]
    public async Task E9_an_inactive_SuperAdmin_does_not_count()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var active = await RoleRows.SuperAdminAsync(host.Db);
        var inactive = await RoleRows.SuperAdminAsync(host.Db);
        await RoleRows.DeactivateAsync(host.Db, inactive);
        using var scope = host.As(active);

        var ex = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Assignments.SetRolesAsync(active, Ids(), default));

        Assert.Equal(AdminRoleError.LastSuperAdmin, ex.Error);
    }

    [Fact]
    public async Task E9_two_SuperAdmins_that_remove_each_other_at_the_same_time_exactly_one_succeeds()
    {
        for (var round = 0; round < 5; round++)
        {
            using var host = await RoleHost.CreateAsync(postgres);
            var a = await RoleRows.SuperAdminAsync(host.Db);
            var b = await RoleRows.SuperAdminAsync(host.Db);
            using var scopeA = host.As(a);
            using var scopeB = host.As(b);

            var results = await Task.WhenAll(
                Outcome(() => scopeA.Assignments.SetRolesAsync(b, Ids(AdminBuiltInRoleIds.Admin), default)),
                Outcome(() => scopeB.Assignments.SetRolesAsync(a, Ids(AdminBuiltInRoleIds.Admin), default)));

            Assert.Single(results, r => r is null);
            Assert.Single(results, r => r is AdminRoleException { Error: AdminRoleError.LastSuperAdmin } or AdminForbiddenException);
            Assert.Equal(1, await host.CountAsync($"SELECT count(*) FROM admin.admin_roles WHERE role_id = '{AdminBuiltInRoleIds.SuperAdmin}'"));
        }
    }

    [Fact]
    public async Task E9_the_row_lock_makes_a_second_deactivation_wait_and_then_see_the_last_SuperAdmin()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var a = await RoleRows.SuperAdminAsync(host.Db);
        var b = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.Anonymous();
        var factory = host.Host.Services.GetRequiredService<AdminDbContextFactory>();
        var locked = new TaskCompletionSource();
        var release = new TaskCompletionSource();

        // The deactivate flow of #4: the check and the write in one unit.
        Task Deactivate(Guid adminId, bool hold) => Task.Run(() => scope.UnitOfWork.ExecuteAsync(async ct =>
        {
            await scope.Assignments.EnsureNotLastSuperAdminAsync(adminId, ct);
            await using var context = await factory.CreateAsync(ct);
            await context.Admins.Where(x => x.Id == adminId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), ct);
            if (hold)
            {
                locked.SetResult();
                await release.Task;
            }

            return true;
        }));

        var first = Deactivate(a, hold: true);
        await locked.Task;
        var second = Deactivate(b, hold: false);
        await Task.Delay(300);
        Assert.False(second.IsCompleted); // waits on the SuperAdmin row lock

        release.SetResult();
        await first;
        var ex = await Assert.ThrowsAsync<AdminRoleException>(() => second);

        Assert.Equal(AdminRoleError.LastSuperAdmin, ex.Error);
        Assert.Equal(1, await host.CountAsync("SELECT count(*) FROM admin.admins WHERE is_active"));
    }

    [Fact]
    public async Task The_documented_lock_order_does_not_deadlock_with_a_parallel_SetRoles()
    {
        for (var round = 0; round < 5; round++)
        {
            using var host = await RoleHost.CreateAsync(postgres);
            var target = await RoleRows.SuperAdminAsync(host.Db);
            var caller = await RoleRows.SuperAdminAsync(host.Db);
            await RoleRows.SuperAdminAsync(host.Db);
            using var scope = host.As(caller);
            using var deactivateScope = host.Anonymous();
            var factory = host.Host.Services.GetRequiredService<AdminDbContextFactory>();
            var stamp = host.Host.Services.GetRequiredService<Auth.IAdminSecurityStamp>();
            using var start = new Barrier(2);

            // #4 deactivate: the last-SuperAdmin check (the lock) first, then the admin row.
            var deactivate = Task.Run(() => deactivateScope.UnitOfWork.ExecuteAsync(async ct =>
            {
                start.SignalAndWait(ct);
                await deactivateScope.Assignments.EnsureNotLastSuperAdminAsync(target, ct);
                await using var context = await factory.CreateAsync(ct);
                await context.Admins.Where(x => x.Id == target).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), ct);
                await stamp.RenewAsync(target, ct);
                return true;
            }));
            var assign = Task.Run(() =>
            {
                start.SignalAndWait();
                return scope.Assignments.SetRolesAsync(target, Ids(AdminBuiltInRoleIds.Admin), default);
            });

            await Task.WhenAll(deactivate, assign).WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(0, await host.CountAsync($"SELECT count(*) FROM admin.admins WHERE id = '{target}' AND is_active"));
            Assert.Equal([AdminBuiltInRoleIds.Admin], await host.RolesOfAsync(target));
        }
    }

    [Fact]
    public async Task EnsureNotLastSuperAdmin_throws_without_an_active_unit()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var only = await RoleRows.SuperAdminAsync(host.Db);
        var other = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.Anonymous();

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Assignments.EnsureNotLastSuperAdminAsync(only, default));

        // In a unit: another active SuperAdmin exists, and a non-SuperAdmin is never the last.
        await scope.UnitOfWork.ExecuteAsync(async ct =>
        {
            await scope.Assignments.EnsureNotLastSuperAdminAsync(only, ct);
            await scope.Assignments.EnsureNotLastSuperAdminAsync(Guid.NewGuid(), ct);
            return true;
        });
        Assert.NotEqual(only, other);
    }

    [Fact]
    public async Task An_invite_is_checked_again_at_accept_against_the_current_set_of_the_inviter()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var inviter = await RoleRows.SuperAdminAsync(host.Db);
        var keeper = await RoleRows.SuperAdminAsync(host.Db);
        using var inviterScope = host.As(inviter);
        using var accept = host.Anonymous();
        var roles = Ids(AdminBuiltInRoleIds.Admin, AdminBuiltInRoleIds.SuperAdmin);

        // At create: the caller. At accept: the inviter, without a session.
        await inviterScope.Assignments.EnsureCanAssignAsync(roles, default);
        await accept.Assignments.EnsureInviterCanAssignAsync(inviter, roles, default);

        // The inviter loses SuperAdmin: the accept is refused.
        using (var keeperScope = host.As(keeper))
        {
            await keeperScope.Assignments.SetRolesAsync(inviter, Ids(AdminBuiltInRoleIds.Admin), default);
        }

        await Assert.ThrowsAsync<AdminForbiddenException>(() => accept.Assignments.EnsureInviterCanAssignAsync(inviter, roles, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => accept.Assignments.EnsureInviterCanAssignAsync(inviter, Ids(AdminBuiltInRoleIds.Manager), default));

        // A deactivated or missing inviter is refused too.
        await accept.Assignments.EnsureInviterCanAssignAsync(keeper, roles, default);
        await RoleRows.DeactivateAsync(host.Db, keeper);
        await Assert.ThrowsAsync<AdminForbiddenException>(() => accept.Assignments.EnsureInviterCanAssignAsync(keeper, roles, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => accept.Assignments.EnsureInviterCanAssignAsync(Guid.NewGuid(), roles, default));
    }

    [Fact]
    public async Task A_change_of_the_own_roles_renews_the_own_stamp()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var keeper = await RoleRows.SuperAdminAsync(host.Db);
        var self = await RoleRows.SuperAdminAsync(host.Db);
        var stamp = await StampAsync(host, self);
        using var scope = host.As(self);

        await scope.Assignments.SetRolesAsync(self, Ids(AdminBuiltInRoleIds.SuperAdmin, AdminBuiltInRoleIds.Manager), default);

        Assert.NotEqual(stamp, await StampAsync(host, self));
        Assert.NotEqual(keeper, self);
    }

    private static HashSet<Guid> Ids(params Guid[] ids) => [.. ids];

    private static Task<string> StampAsync(RoleHost host, Guid adminId) =>
        host.ScalarAsync<string>($"SELECT security_stamp FROM admin.admins WHERE id = '{adminId}'");

    private static async Task<Exception?> Outcome(Func<Task> call)
    {
        try
        {
            await call();
            return null;
        }
        catch (Exception ex) when (ex is AdminRoleException or AdminForbiddenException)
        {
            return ex;
        }
    }
}
