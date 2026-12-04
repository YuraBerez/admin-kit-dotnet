using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Roles;
using AdminKit.TestModule;

namespace AdminKit.IntegrationTests.Roles;

/// <summary>
/// Privilege escalation through the role services. Every denied call throws and leaves the database
/// unchanged. Rules E4 to E8 run with a test registry in which the management permissions are not
/// SuperAdmin only (decision Q1 keeps them SuperAdmin only in 0.1).
/// </summary>
public sealed class RoleEscalationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Read = TestModulePermissions.Read;
    private const string Secret = TestModulePermissions.Secret;
    private const string RolesManage = AdminKitPermissions.RolesManage;
    private const string AdminsManage = AdminKitPermissions.AdminsManage;

    [Fact]
    public async Task E1_an_admin_with_every_permission_except_the_SuperAdmin_only_ones_cannot_manage_roles()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var admin = await RoleRows.AdminWithAsync(host.Db, Read, Secret);
        var roleId = await RoleRows.CreateCustomAsync(host.Db, Read);
        using var scope = host.As(admin);

        await AssertDeniedAsync(host, MissingPermission, AllCalls(scope, roleId, admin));
    }

    [Fact]
    public async Task E1_a_SuperAdmin_without_an_MFA_session_cannot_manage_roles()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var roleId = await RoleRows.CreateCustomAsync(host.Db, Read);
        using var scope = host.As(superAdmin, mfa: false);

        await AssertDeniedAsync(host, AdminForbiddenReason.MfaRequired, AllCalls(scope, roleId, superAdmin));
    }

    [Fact]
    public async Task E1_an_anonymous_caller_cannot_manage_roles()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var roleId = await RoleRows.CreateCustomAsync(host.Db, Read);
        using var scope = host.Anonymous();

        await AssertDeniedAsync(host, AdminForbiddenReason.NotSignedIn, AllCalls(scope, roleId, Guid.NewGuid()));
    }

    [Fact]
    public async Task E4_a_caller_cannot_create_a_role_or_grant_itself_a_permission_that_it_lacks()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var ownRole = await RoleRows.CreateCustomAsync(host.Db, RolesManage, AdminsManage, Read);
        var caller = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, caller, ownRole);
        using var scope = host.As(caller);

        await AssertDeniedAsync(host, MissingPermission,
            () => scope.Roles.CreateAsync("Escalate", null, Set(Read, Secret), default),
            () => scope.Roles.UpdateAsync(ownRole, 1, "Own", null, Set(RolesManage, AdminsManage, Read, Secret), default));

        // A role inside the caller's own set works.
        var id = await scope.Roles.CreateAsync("Reader", null, Set(Read), default);
        Assert.Equal(Read, await host.PermissionsOfAsync(id));
    }

    [Fact]
    public async Task E5_a_caller_cannot_edit_or_delete_a_role_stronger_than_itself()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var caller = await RoleRows.AdminWithAsync(host.Db, RolesManage, Read);
        var stronger = await RoleRows.CreateCustomAsync(host.Db, Read, Secret);
        using var scope = host.As(caller);

        await AssertDeniedAsync(host, MissingPermission,
            () => scope.Roles.UpdateAsync(stronger, 1, "Weaker", null, Set(Read), default),
            () => scope.Roles.DeleteAsync(stronger, 1, default));
    }

    [Fact]
    public async Task E6_a_caller_cannot_assign_a_role_stronger_than_itself_to_itself_or_another_admin()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var callerRole = await RoleRows.CreateCustomAsync(host.Db, AdminsManage, Read);
        var caller = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, caller, callerRole);
        var other = Guid.NewGuid();
        await RoleRows.CreateAdminAsync(host.Db, other);
        var stronger = await RoleRows.CreateCustomAsync(host.Db, Read, Secret);
        using var scope = host.As(caller);

        await AssertDeniedAsync(host, MissingPermission,
            () => scope.Assignments.SetRolesAsync(caller, Ids(callerRole, stronger), default),
            () => scope.Assignments.SetRolesAsync(other, Ids(stronger), default),
            () => scope.Assignments.SetRolesAsync(other, Ids(AdminBuiltInRoleIds.SuperAdmin), default),
            () => scope.Assignments.EnsureCanAssignAsync(Ids(stronger), default));

        // A role that gives nothing new works, also for itself.
        var weaker = await RoleRows.CreateCustomAsync(host.Db, Read);
        await scope.Assignments.SetRolesAsync(caller, Ids(callerRole, weaker), default);
        await scope.Assignments.SetRolesAsync(other, Ids(weaker), default);
        Assert.Equal(Ids(weaker).Order(), await host.RolesOfAsync(other));
    }

    [Fact]
    public async Task E6_a_caller_cannot_remove_a_role_stronger_than_itself()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var caller = await RoleRows.AdminWithAsync(host.Db, AdminsManage, Read, Secret);
        var other = Guid.NewGuid();
        var stronger = await RoleRows.CreateCustomAsync(host.Db, Read, Secret, RolesManage);
        var weaker = await RoleRows.CreateCustomAsync(host.Db, Read);
        await RoleRows.AssignAsync(host.Db, other, weaker);
        await RoleRows.AssignAsync(host.Db, other, stronger);
        using var scope = host.As(caller);

        // E7 also denies it (the target is stronger); the removed role is checked first.
        await AssertDeniedAsync(host, MissingPermission, () => scope.Assignments.SetRolesAsync(other, Ids(weaker), default));
    }

    [Fact]
    public async Task E7_a_caller_cannot_change_the_roles_of_an_admin_stronger_than_itself()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var caller = await RoleRows.AdminWithAsync(host.Db, AdminsManage, Read);
        var weaker = await RoleRows.CreateCustomAsync(host.Db, Read);
        var stronger = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, stronger, await RoleRows.CreateCustomAsync(host.Db, Secret));
        var strongerRole = (await host.RolesOfAsync(stronger))[0];
        using var scope = host.As(caller);

        // Adding a weak role to a stronger admin is denied too: the target set is not in the caller's set.
        await AssertDeniedAsync(host, MissingPermission,
            () => scope.Assignments.SetRolesAsync(stronger, Ids(weaker, strongerRole), default));
    }

    [Fact]
    public async Task E8_only_a_SuperAdmin_adds_or_removes_the_SuperAdmin_role_even_with_every_permission()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var everything = await RoleRows.CreateCustomAsync(host.Db, RolesManage, AdminsManage, AdminKitPermissions.SettingsManage, Read, Secret);
        var caller = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, caller, everything);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var other = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(caller);

        await AssertDeniedAsync(host, MissingPermission,
            () => scope.Assignments.SetRolesAsync(caller, Ids(everything, AdminBuiltInRoleIds.SuperAdmin), default),
            () => scope.Assignments.SetRolesAsync(superAdmin, Ids(everything), default),
            () => scope.Assignments.EnsureCanAssignAsync(Ids(AdminBuiltInRoleIds.SuperAdmin), default));

        // A SuperAdmin can.
        using var superScope = host.As(superAdmin);
        await superScope.Assignments.SetRolesAsync(other, Ids(everything), default);
        Assert.Equal([everything], await host.RolesOfAsync(other));
    }

    [Fact]
    public async Task E2_no_caller_edits_or_deletes_a_built_in_role_by_a_forged_ID()
    {
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var caller = await RoleRows.AdminWithAsync(host.Db, RolesManage, AdminsManage, AdminKitPermissions.SettingsManage, Read, Secret);
        using var scope = host.As(caller);
        var before = await host.SnapshotAsync();

        foreach (var id in new[] { AdminBuiltInRoleIds.Admin, AdminBuiltInRoleIds.Manager, AdminBuiltInRoleIds.SuperAdmin })
        {
            Assert.Equal(AdminRoleError.ReadOnly, (await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.UpdateAsync(id, 1, "Mine", null, Set(Read), default))).Error);
            Assert.Equal(AdminRoleError.ReadOnly, (await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.DeleteAsync(id, 1, default))).Error);
        }

        Assert.Equal(before, await host.SnapshotAsync());
    }

    private const AdminForbiddenReason MissingPermission = AdminForbiddenReason.MissingPermission;

    /// <summary>Every method of both services; a denied caller gets the same reason from each.</summary>
    [Fact]
    public async Task The_pickers_offer_only_what_the_caller_may_give()
    {
        // E4 for the permission picker, E6 and E8 for the role picker.
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var caller = await RoleRows.AdminWithAsync(host.Db, RolesManage, AdminsManage, Read);
        var weaker = await RoleRows.CreateCustomAsync(host.Db, Read);
        var stronger = await RoleRows.CreateCustomAsync(host.Db, Read, Secret);
        using var scope = host.As(caller);

        var permissions = await scope.Roles.GetGrantablePermissionsAsync(default);
        var roles = (await scope.Assignments.ListAssignableAsync(default)).ToDictionary(r => r.Id, r => r.Assignable);

        Assert.Equal([AdminsManage, Read, RolesManage], permissions.Select(p => p.Name));
        Assert.True(roles[weaker]);
        Assert.False(roles[stronger]);
        Assert.False(roles[AdminBuiltInRoleIds.SuperAdmin]);
    }

    [Fact]
    public async Task The_editor_lock_matches_E5_a_role_with_a_permission_outside_the_grantable_set_cannot_be_saved()
    {
        // The role editor opens a custom role read-only when it stores a registered permission that
        // GetGrantablePermissionsAsync does not give. These are the roles whose save E5 refuses.
        using var host = await RoleHost.CreateAsync(postgres, open: true);
        var caller = await RoleRows.AdminWithAsync(host.Db, RolesManage, Read);
        var stronger = await RoleRows.CreateCustomAsync(host.Db, Read, Secret);
        var weaker = await RoleRows.CreateCustomAsync(host.Db, Read);
        using var scope = host.As(caller);

        var grantable = (await scope.Roles.GetGrantablePermissionsAsync(default)).Select(p => p.Name).ToHashSet();
        var locked = (await scope.Roles.GetAsync(stronger, default))!.Permissions.Where(p => !grantable.Contains(p));

        Assert.Equal([Secret], locked);
        await AssertDeniedAsync(host, MissingPermission,
            () => scope.Roles.UpdateAsync(stronger, 1, "Same", null, Set(Read, Secret), default),
            () => scope.Roles.UpdateAsync(stronger, 1, "Same", null, Set(Read), default));
        Assert.All((await scope.Roles.GetAsync(weaker, default))!.Permissions, p => Assert.Contains(p, grantable));
        await scope.Roles.UpdateAsync(weaker, 1, "Weaker", null, Set(Read), default);
    }

    private static Func<Task>[] AllCalls(AdminScope scope, Guid roleId, Guid adminId) =>
    [
        () => scope.Roles.ListAsync(default),
        () => scope.Roles.GetAsync(roleId, default),
        () => scope.Roles.GetGrantablePermissionsAsync(default),
        () => scope.Roles.CreateAsync("New role", null, Set(Read), default),
        () => scope.Roles.UpdateAsync(roleId, 1, "Changed", null, Set(), default),
        () => scope.Roles.DeleteAsync(roleId, 1, default),
        () => scope.Roles.ConvertToCustomAsync(roleId, 1, default),
        () => scope.Assignments.GetRolesAsync(adminId, default),
        () => scope.Assignments.ListAssignableAsync(default),
        () => scope.Assignments.SetRolesAsync(adminId, Ids(roleId), default),
        () => scope.Assignments.SetRolesAsync(adminId, Ids(), default),
        () => scope.Assignments.EnsureCanAssignAsync(Ids(roleId), default),
    ];

    private static async Task AssertDeniedAsync(RoleHost host, AdminForbiddenReason reason, params Func<Task>[] calls)
    {
        var before = await host.SnapshotAsync();
        var stamps = host.Stamps.Count;
        foreach (var call in calls)
        {
            var ex = await Assert.ThrowsAsync<AdminForbiddenException>(call);
            Assert.Equal(reason, ex.Reason);
        }

        Assert.Equal(before, await host.SnapshotAsync());
        Assert.Equal(stamps, host.Stamps.Count);
        Assert.Empty(host.Audit.Changes);
        Assert.Empty(host.Audit.Assignments);
    }

    private static HashSet<string> Set(params string[] permissions) => new(permissions, StringComparer.Ordinal);

    private static HashSet<Guid> Ids(params Guid[] ids) => [.. ids];
}
