using AdminKit.Authorization;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>Admin and role rows by direct inserts, until the role services (#5 PR 3).</summary>
internal static class RoleRows
{
    /// <summary>Creates a custom role with the permissions and returns its ID.</summary>
    public static async Task<Guid> CreateCustomAsync(string db, params string[] permissions)
    {
        var id = Guid.NewGuid();
        var name = "role-" + id.ToString("N")[..8];
        await Sql.ExecAsync(db, """
            INSERT INTO admin.roles (id, name, normalized_name, kind, created_at, updated_at, updated_by, version)
            VALUES (@p0, @p1, upper(@p1), 'custom', now(), now(), 'system:test', 1)
            """, id, name);
        foreach (var permission in permissions)
        {
            await Sql.ExecAsync(db, "INSERT INTO admin.role_permissions (role_id, permission) VALUES (@p0, @p1)", id, permission);
        }

        return id;
    }

    /// <summary>Creates the admin row when it does not exist (active), then assigns the role.</summary>
    public static async Task AssignAsync(string db, Guid adminId, Guid roleId)
    {
        await CreateAdminAsync(db, adminId);
        await Sql.ExecAsync(db, "INSERT INTO admin.admin_roles (admin_id, role_id, assigned_at, assigned_by) VALUES (@p0, @p1, now(), 'system:test')", adminId, roleId);
    }

    /// <summary>Creates an admin row without a role when it does not exist.</summary>
    public static Task CreateAdminAsync(string db, Guid adminId, bool active = true) =>
        Sql.ExecAsync(db, """
            INSERT INTO admin.admins (id, email, normalized_email, display_name, password_hash, password_changed_at, security_stamp,
                mfa_enabled, access_failed_count, is_active, created_at, created_by, version)
            VALUES (@p0, @p1, upper(@p1), 'Test Admin', 'not-a-hash', now(), 'stamp', false, 0, @p2, now(), 'system:test', 1)
            ON CONFLICT (id) DO NOTHING
            """, adminId, adminId.ToString("N") + "@example.com", active);

    public static Task DeactivateAsync(string db, Guid adminId) =>
        Sql.ExecAsync(db, "UPDATE admin.admins SET is_active = false WHERE id = @p0", adminId);

    /// <summary>A new admin ID with a new custom role that holds the permissions.</summary>
    public static async Task<Guid> AdminWithAsync(string db, params string[] permissions)
    {
        var adminId = Guid.NewGuid();
        await AssignAsync(db, adminId, await CreateCustomAsync(db, permissions));
        return adminId;
    }

    public static async Task<Guid> SuperAdminAsync(string db)
    {
        var adminId = Guid.NewGuid();
        await AssignAsync(db, adminId, AdminBuiltInRoleIds.SuperAdmin);
        return adminId;
    }

    public static Task RevokeAsync(string db, Guid roleId, string permission) =>
        Sql.ExecAsync(db, "DELETE FROM admin.role_permissions WHERE role_id = @p0 AND permission = @p1", roleId, permission);
}
