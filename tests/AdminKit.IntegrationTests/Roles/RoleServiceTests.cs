using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Roles;
using AdminKit.TestModule;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.IntegrationTests.Roles;

/// <summary><see cref="IAdminRoleService"/> on a real database, with a SuperAdmin caller.</summary>
public sealed class RoleServiceTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Read = TestModulePermissions.Read;
    private const string Secret = TestModulePermissions.Secret;

    [Fact]
    public async Task Create_get_update_and_delete_a_custom_role()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(superAdmin);

        var id = await scope.Roles.CreateAsync("  Support  ", "Answers tickets", Set(Read), default);
        var created = await scope.Roles.GetAsync(id, default);

        Assert.NotNull(created);
        Assert.Equal(("Support", "Answers tickets", AdminRoleKinds.Custom, 1), (created.Name, created.Description, created.Kind, created.Version));
        Assert.Equal([Read], created.Permissions);
        Assert.Equal(superAdmin.ToString(), await host.ScalarAsync<string>($"SELECT updated_by FROM admin.roles WHERE id = '{id}'"));

        await scope.Roles.UpdateAsync(id, 1, "Support desk", null, Set(Read, Secret), default);
        var updated = await scope.Roles.GetAsync(id, default);

        Assert.Equal(("Support desk", null, 2), (updated!.Name, updated.Description, updated.Version));
        Assert.Equal([Read, Secret], updated.Permissions);

        await scope.Roles.DeleteAsync(id, 2, default);

        Assert.Null(await scope.Roles.GetAsync(id, default));
        Assert.Equal(0, await host.CountAsync($"SELECT count(*) FROM admin.role_permissions WHERE role_id = '{id}'"));
        Assert.Equal(["roles.create", "roles.update", "roles.delete"], host.Audit.Changes.Select(c => c.Action));
        Assert.Equal(new AdminRoleSnapshot("Support", "Answers tickets", AdminRoleKinds.Custom, [Read]), host.Audit.Changes[1].Before, SnapshotComparer.Instance);
        Assert.Equal(new AdminRoleSnapshot("Support desk", null, AdminRoleKinds.Custom, [Read, Secret]), host.Audit.Changes[1].After, SnapshotComparer.Instance);
        Assert.All(host.Audit.Changes, c => Assert.Equal(superAdmin.ToString(), c.Actor.Id));
    }

    [Fact]
    public async Task List_shows_the_kind_and_the_number_of_permissions_and_admins()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var roleId = await RoleRows.CreateCustomAsync(host.Db, Read, Secret);
        await RoleRows.AssignAsync(host.Db, Guid.NewGuid(), roleId);
        await RoleRows.AssignAsync(host.Db, Guid.NewGuid(), roleId);
        using var scope = host.As(superAdmin);

        var roles = await scope.Roles.ListAsync(default);

        var custom = Assert.Single(roles, r => r.Id == roleId);
        Assert.Equal((AdminRoleKinds.Custom, 2, 2), (custom.Kind, custom.PermissionCount, custom.AdminCount));
        var builtIn = Assert.Single(roles, r => r.Id == AdminBuiltInRoleIds.SuperAdmin);
        Assert.Equal((AdminRoleKinds.BuiltIn, 1), (builtIn.Kind, builtIn.AdminCount));
        Assert.Equal(7, builtIn.PermissionCount); // five built-in permissions and two of the test module
    }

    [Fact]
    public async Task A_SuperAdmin_may_give_every_permission_except_the_SuperAdmin_only_ones_and_every_role()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var custom = await RoleRows.CreateCustomAsync(host.Db, Read);
        using var scope = host.As(superAdmin);

        var permissions = await scope.Roles.GetGrantablePermissionsAsync(default);
        var roles = await scope.Assignments.ListAssignableAsync(default);

        Assert.Equal([AdminKitPermissions.AuditRead, Read, Secret, AdminKitPermissions.SystemHealth], permissions.Select(p => p.Name));
        Assert.Equal(["Admin", "Manager", "SuperAdmin"], roles.Take(3).Select(r => r.Name)); // built-in first, then by name
        Assert.Contains(roles, r => r.Id == custom && r.Kind == AdminRoleKinds.Custom);
        Assert.All(roles, r => Assert.True(r.Assignable, r.Name));
    }

    [Fact]
    public async Task E2_built_in_and_code_roles_are_read_only_also_for_a_SuperAdmin()
    {
        using var host = await RoleHost.CreateAsync(postgres, configure: o => o.AddRole("Auditor", Read));
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(superAdmin);
        Assert.True(await scope.Authorization.HasPermissionAsync(AdminKitPermissions.RolesManage)); // runs the code role sync
        var codeRole = await host.ScalarAsync<Guid>("SELECT id FROM admin.roles WHERE name = 'Auditor'");
        var before = await host.SnapshotAsync();

        foreach (var id in new[] { AdminBuiltInRoleIds.SuperAdmin, AdminBuiltInRoleIds.Manager, codeRole })
        {
            var update = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.UpdateAsync(id, 1, "Changed", null, Set(), default));
            var delete = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.DeleteAsync(id, 1, default));
            var convert = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.ConvertToCustomAsync(id, 1, default));
            Assert.Equal(AdminRoleError.ReadOnly, update.Error);
            Assert.Equal(AdminRoleError.ReadOnly, delete.Error);
            Assert.Equal(AdminRoleError.NotRemovedFromCode, convert.Error);
        }

        Assert.Equal(before, await host.SnapshotAsync());
        Assert.DoesNotContain(host.Audit.Changes, c => c.Action != "roles.sync");
    }

    [Fact]
    public async Task A_role_removed_from_code_can_be_converted_to_custom_or_deleted()
    {
        string db;
        Guid superAdmin;
        using (var before = await RoleHost.CreateAsync(postgres, configure: o => o.AddRole("Old", Read).AddRole("Older", Read)))
        {
            db = before.Db;
            superAdmin = await RoleRows.SuperAdminAsync(db);
            using var first = before.As(superAdmin);
            Assert.True(await first.Authorization.HasPermissionAsync(AdminKitPermissions.RolesManage)); // the sync inserts both
        }

        // A later process without the roles.
        using var host = RoleHost.On(db);
        using var scope = host.As(superAdmin);
        Assert.True(await scope.Authorization.HasPermissionAsync(AdminKitPermissions.RolesManage)); // the sync marks both removed
        var old = await host.ScalarAsync<Guid>("SELECT id FROM admin.roles WHERE name = 'Old'");
        var older = await host.ScalarAsync<Guid>("SELECT id FROM admin.roles WHERE name = 'Older'");
        var version = (await scope.Roles.GetAsync(old, default))!.Version;

        Assert.True((await scope.Roles.ListAsync(default)).Single(r => r.Id == old).RemovedFromCode);
        await scope.Roles.ConvertToCustomAsync(old, version, default);
        await scope.Roles.DeleteAsync(older, (await scope.Roles.GetAsync(older, default))!.Version, default);

        var converted = await scope.Roles.GetAsync(old, default);
        Assert.Equal((AdminRoleKinds.Custom, false, version + 1), (converted!.Kind, converted.RemovedFromCode, converted.Version));
        Assert.Null(await scope.Roles.GetAsync(older, default));
        Assert.Contains(host.Audit.Changes, c => c.Action == "roles.sync" && c.RoleId == old && c.Actor.Id == "system:role-sync" && c.Before!.Permissions.Count == 1 && c.After!.Permissions.Count == 0);
        Assert.Contains(host.Audit.Changes, c => c.Action == "roles.convert" && c.RoleId == old && c.After!.Kind == AdminRoleKinds.Custom);
    }

    [Fact]
    public async Task E11_a_role_removed_from_code_is_not_converted_when_this_process_declares_it_again_before_its_sync()
    {
        using var first = await RoleHost.CreateAsync(postgres, configure: o => o.AddRole("Support", Read));
        var superAdmin = await RoleRows.SuperAdminAsync(first.Db);
        using (var scope = first.As(superAdmin))
        {
            Assert.True(await scope.Authorization.HasPermissionAsync(AdminKitPermissions.RolesManage)); // inserts Support
        }

        // An older process that declares Support again starts first...
        using var older = RoleHost.On(first.Db, configure: o => o.AddRole("Support", Read));
        older.Host.Services.GetRequiredService<AdminCodeRoleSync>();
        await Task.Delay(20);

        // ...then a newer process without it marks Support removed. The older one only reads from now on.
        using (var newer = RoleHost.On(first.Db))
        using (var scope = newer.As(superAdmin))
        {
            Assert.True(await scope.Authorization.HasPermissionAsync(AdminKitPermissions.RolesManage));
        }

        var roleId = await first.ScalarAsync<Guid>("SELECT id FROM admin.roles WHERE name = 'Support'");
        using var olderScope = older.As(superAdmin);
        var details = await olderScope.Roles.GetAsync(roleId, default);
        Assert.True(details!.RemovedFromCode);

        var ex = await Assert.ThrowsAsync<AdminRoleException>(() => olderScope.Roles.ConvertToCustomAsync(roleId, details.Version, default));

        Assert.Equal(AdminRoleError.NameReserved, ex.Error);
        Assert.Equal(AdminRoleKinds.Code, await first.ScalarAsync<string>($"SELECT kind FROM admin.roles WHERE id = '{roleId}'"));
    }

    [Fact]
    public async Task E3_an_unknown_or_SuperAdmin_only_permission_is_rejected()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.As(await RoleRows.SuperAdminAsync(host.Db));
        var before = await host.SnapshotAsync();

        var unknown = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.CreateAsync("Support", null, Set(Read, "module.unknown"), default));
        var superAdminOnly = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.CreateAsync("Support", null, Set(AdminKitPermissions.AdminsManage), default));

        Assert.Equal((AdminRoleError.UnknownPermission, "module.unknown"), (unknown.Error, unknown.Detail));
        Assert.Equal((AdminRoleError.SuperAdminOnlyPermission, AdminKitPermissions.AdminsManage), (superAdminOnly.Error, superAdminOnly.Detail));
        Assert.Equal(before, await host.SnapshotAsync());
    }

    [Fact]
    public async Task An_unknown_stored_permission_is_removed_on_the_next_save()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.As(await RoleRows.SuperAdminAsync(host.Db));
        var roleId = await RoleRows.CreateCustomAsync(host.Db, Read, "removed.module_permission");

        Assert.Equal([Read, "removed.module_permission"], (await scope.Roles.GetAsync(roleId, default))!.Permissions);
        await scope.Roles.UpdateAsync(roleId, 1, "Kept", null, Set(Read), default);

        Assert.Equal(Read, await host.PermissionsOfAsync(roleId));
    }

    [Fact]
    public async Task E10_an_assigned_role_is_not_deleted_and_the_error_has_the_number_of_admins()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.As(await RoleRows.SuperAdminAsync(host.Db));
        var roleId = await RoleRows.CreateCustomAsync(host.Db, Read);
        await RoleRows.AssignAsync(host.Db, Guid.NewGuid(), roleId);
        await RoleRows.AssignAsync(host.Db, Guid.NewGuid(), roleId);

        var ex = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.DeleteAsync(roleId, 1, default));

        Assert.Equal((AdminRoleError.Assigned, 2), (ex.Error, ex.Count));
        Assert.Equal(1, await host.CountAsync($"SELECT count(*) FROM admin.roles WHERE id = '{roleId}'"));
    }

    [Theory]
    [InlineData("SuperAdmin")]
    [InlineData("manager")]
    public async Task E11_a_built_in_name_is_reserved(string name)
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.As(await RoleRows.SuperAdminAsync(host.Db));

        var ex = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.CreateAsync(name, null, Set(), default));

        Assert.Equal(AdminRoleError.NameReserved, ex.Error);
    }

    [Fact]
    public async Task E11_a_declared_code_role_name_is_reserved_before_its_first_sync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);

        // The role is declared in this process only; the migrate above did not know it.
        using var host = RoleHost.On(db, configure: o => o.AddRole("Support", Read));
        using var scope = host.As(await RoleRows.SuperAdminAsync(db));

        var ex = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.CreateAsync("support", null, Set(Read), default));

        Assert.Equal(AdminRoleError.NameReserved, ex.Error);
        Assert.Equal(0, await host.CountAsync("SELECT count(*) FROM admin.roles WHERE kind = 'custom'"));
    }

    [Fact]
    public async Task E11_a_name_that_another_role_has_is_taken_in_any_case()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.As(await RoleRows.SuperAdminAsync(host.Db));
        await scope.Roles.CreateAsync("Support", null, Set(), default);
        var other = await scope.Roles.CreateAsync("Billing", null, Set(), default);

        var create = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.CreateAsync("SUPPORT", null, Set(), default));
        var rename = await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.UpdateAsync(other, 1, "support", null, Set(), default));
        await scope.Roles.UpdateAsync(other, 1, "BILLING", null, Set(), default); // its own name in another case

        Assert.Equal(AdminRoleError.NameTaken, create.Error);
        Assert.Equal(AdminRoleError.NameTaken, rename.Error);
    }

    [Fact]
    public async Task Two_editors_with_the_same_version_the_second_save_fails()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var first = host.As(await RoleRows.SuperAdminAsync(host.Db));
        using var second = host.As(await RoleRows.SuperAdminAsync(host.Db));
        var roleId = await first.Roles.CreateAsync("Support", null, Set(), default);

        await first.Roles.UpdateAsync(roleId, 1, "Support", "first", Set(Read), default);
        var update = await Assert.ThrowsAsync<AdminRoleException>(() => second.Roles.UpdateAsync(roleId, 1, "Support", "second", Set(), default));
        var delete = await Assert.ThrowsAsync<AdminRoleException>(() => second.Roles.DeleteAsync(roleId, 1, default));

        Assert.Equal(AdminRoleError.Concurrency, update.Error);
        Assert.Equal(AdminRoleError.Concurrency, delete.Error);
        Assert.Equal("first", (await first.Roles.GetAsync(roleId, default))!.Description);
    }

    [Fact]
    public async Task A_missing_role_gives_not_found()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.As(await RoleRows.SuperAdminAsync(host.Db));

        Assert.Null(await scope.Roles.GetAsync(Guid.NewGuid(), default));
        Assert.Equal(AdminRoleError.NotFound, (await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.UpdateAsync(Guid.NewGuid(), 1, "x", null, Set(), default))).Error);
        Assert.Equal(AdminRoleError.NotFound, (await Assert.ThrowsAsync<AdminRoleException>(() => scope.Roles.DeleteAsync(Guid.NewGuid(), 1, default))).Error);
    }

    [Fact]
    public async Task A_role_change_clears_the_cache_and_notifies_only_after_the_commit()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        using var scope = host.As(await RoleRows.SuperAdminAsync(host.Db));
        var roleId = await scope.Roles.CreateAsync("Support", null, Set(Read), default);
        var events = new List<AdminRoleEvent>();
        host.Changes.Changed += (_, e) => events.Add(e);
        var generation = host.Cache.Generation;

        // Inside an outer unit that then fails: nothing after the commit runs.
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.UnitOfWork.ExecuteAsync<bool>(async ct =>
        {
            await scope.Roles.UpdateAsync(roleId, 1, "Support", null, Set(), ct);
            Assert.Equal(generation, host.Cache.Generation);
            throw new InvalidOperationException("the outer work failed");
        }));

        Assert.Equal(generation, host.Cache.Generation);
        Assert.Empty(events);
        Assert.Equal(Read, await host.PermissionsOfAsync(roleId));

        await scope.Roles.UpdateAsync(roleId, 1, "Support", null, Set(), default);

        Assert.True(host.Cache.Generation > generation);
        Assert.Equal(new AdminRoleChanged(roleId, "Support", "roles.update"), Assert.Single(events));
    }

    [Fact]
    public async Task Two_hosts_a_permission_removed_by_the_role_service_on_host_A_denies_the_next_write_on_host_B()
    {
        using var hostA = await RoleHost.CreateAsync(postgres);
        var timeB = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        using var hostB = RoleHost.On(hostA.Db, time: timeB);
        var roleId = await RoleRows.CreateCustomAsync(hostA.Db, Read);
        var admin = Guid.NewGuid();
        await RoleRows.AssignAsync(hostA.Db, admin, roleId);
        using var superAdmin = hostA.As(await RoleRows.SuperAdminAsync(hostA.Db));
        using var circuitB = hostB.As(admin);

        // A page render on host B caches the set.
        Assert.True(await circuitB.Authorization.HasPermissionAsync(Read));

        await superAdmin.Roles.UpdateAsync(roleId, 1, "Reader", null, Set(), default);

        // Host B: a view in the cache lifetime is still allowed (decision Q5); a write is denied at once.
        Assert.True(await circuitB.Authorization.HasPermissionAsync(Read));
        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => circuitB.UnitOfWork.ExecuteAsync(async ct =>
        {
            await circuitB.Authorization.EnsurePermissionAsync(Read, ct);
            return true;
        }));
        Assert.Equal(AdminForbiddenReason.MissingPermission, ex.Reason);

        timeB.Advance(AdminPermissionCache.Lifetime);
        Assert.False(await circuitB.Authorization.HasPermissionAsync(Read));
    }

    private static HashSet<string> Set(params string[] permissions) => new(permissions, StringComparer.Ordinal);

    /// <summary>Compares snapshots by value, also the permission list.</summary>
    private sealed class SnapshotComparer : IEqualityComparer<AdminRoleSnapshot?>
    {
        public static readonly SnapshotComparer Instance = new();

        public bool Equals(AdminRoleSnapshot? x, AdminRoleSnapshot? y) =>
            x is not null && y is not null && (x.Name, x.Description, x.Kind) == (y.Name, y.Description, y.Kind) && x.Permissions.SequenceEqual(y.Permissions);

        public int GetHashCode(AdminRoleSnapshot? obj) => obj?.Name.GetHashCode(StringComparison.Ordinal) ?? 0;
    }
}
