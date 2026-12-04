using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.IntegrationTests.Roles;
using AdminKit.TestModule;

namespace AdminKit.IntegrationTests.Audit;

/// <summary>Role management, assignments and the code-role sync write their entries to <c>audit_entries</c> in the unit of the change.</summary>
public sealed class AuditRoleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Entries = """
        SELECT coalesce(string_agg(concat_ws('|', action, actor_kind, actor_id, target_type, target_id, outcome,
                                             coalesce(before::text, '-'), coalesce(after::text, '-')), E'\n' ORDER BY id), '')
        FROM admin.audit_entries
        """;

    [Fact]
    public async Task Role_create_update_and_delete_are_recorded_with_the_actor_and_before_and_after()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(superAdmin);

        var id = await scope.Roles.CreateAsync("Support", "Answers tickets", Set(TestModulePermissions.Read), default);
        await scope.Roles.UpdateAsync(id, 1, "Support desk", null, Set(TestModulePermissions.Read, TestModulePermissions.Secret), default);
        await scope.Roles.DeleteAsync(id, 2, default);

        var v1 = $$"""{"Kind": "custom", "Name": "Support", "Description": "Answers tickets", "Permissions": ["{{TestModulePermissions.Read}}"]}""";
        var v2 = $$"""{"Kind": "custom", "Name": "Support desk", "Description": null, "Permissions": ["{{TestModulePermissions.Read}}", "{{TestModulePermissions.Secret}}"]}""";
        Assert.Equal(
            string.Join('\n',
                $"roles.create|admin|{superAdmin}|role|{id}|succeeded|-|{v1}",
                $"roles.update|admin|{superAdmin}|role|{id}|succeeded|{v1}|{v2}",
                $"roles.delete|admin|{superAdmin}|role|{id}|succeeded|{v2}|-"),
            await host.ScalarAsync<string>(Entries));
    }

    [Fact]
    public async Task An_assignment_is_recorded_with_the_role_names_before_and_after()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var roleId = await RoleRows.CreateCustomAsync(host.Db, TestModulePermissions.Read);
        var adminId = Guid.NewGuid();
        await RoleRows.CreateAdminAsync(host.Db, adminId);
        var roleName = await host.ScalarAsync<string>($"SELECT name FROM admin.roles WHERE id = '{roleId}'");
        using var scope = host.As(superAdmin);

        await scope.Assignments.SetRolesAsync(adminId, new HashSet<Guid> { roleId }, default);

        Assert.Equal(
            $$"""admins.roles.assign|admin|{{superAdmin}}|admin|{{adminId}}|succeeded|{"Roles": []}|{"Roles": ["{{roleName}}"]}""",
            await host.ScalarAsync<string>(Entries));
    }

    [Fact]
    public async Task The_code_role_sync_is_recorded_with_the_system_actor()
    {
        using var host = await RoleHost.CreateAsync(postgres, configure: o => o.AddRole("Auditor", TestModulePermissions.Read), recordAudit: false);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(superAdmin);

        Assert.True(await scope.Authorization.HasPermissionAsync(AdminKitPermissions.RolesManage)); // runs the code role sync

        var roleId = await host.ScalarAsync<Guid>("SELECT id FROM admin.roles WHERE name = 'Auditor'");
        Assert.Equal(
            $$"""roles.sync|system|system:role-sync|role|{{roleId}}|succeeded|-|{"Kind": "code", "Name": "Auditor", "Description": null, "Permissions": ["{{TestModulePermissions.Read}}"]}""",
            await host.ScalarAsync<string>(Entries));
        Assert.Equal("system:role-sync", await host.ScalarAsync<string>("SELECT actor_name FROM admin.audit_entries"));
    }

    [Fact]
    public async Task A_rollback_of_the_caller_leaves_no_role_and_no_entry()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        using var scope = host.As(superAdmin);

        await Assert.ThrowsAsync<TimeoutException>(() => scope.UnitOfWork.ExecuteAsync<bool>(async ct =>
        {
            await scope.Roles.CreateAsync("Support", null, Set(TestModulePermissions.Read), ct);
            throw new TimeoutException("after the change");
        }));

        Assert.Equal(0, await host.CountAsync("SELECT count(*) FROM admin.roles WHERE name = 'Support'"));
        Assert.Equal(0, await host.CountAsync("SELECT count(*) FROM admin.audit_entries"));
    }

    private static HashSet<string> Set(params string[] permissions) => new(permissions, StringComparer.Ordinal);
}
