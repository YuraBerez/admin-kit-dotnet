namespace AdminKit.Data;

/// <summary>The kinds of a role (column <c>roles.kind</c>).</summary>
internal static class AdminRoleKinds
{
    /// <summary>SuperAdmin, Admin, Manager: seeded rows, permissions from code.</summary>
    public const string BuiltIn = "built_in";

    /// <summary>Declared with <c>o.AddRole(...)</c>, synced on start.</summary>
    public const string Code = "code";

    /// <summary>Created in the UI.</summary>
    public const string Custom = "custom";
}

/// <summary>A row of <c>admin.roles</c>.</summary>
internal sealed class AdminRole
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    /// <summary>The name in upper case (invariant), unique.</summary>
    public required string NormalizedName { get; set; }

    public string? Description { get; set; }

    /// <summary>One of <see cref="AdminRoleKinds"/>.</summary>
    public required string Kind { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The actor ID, for example an admin ID or <c>system:role-sync</c>.</summary>
    public required string UpdatedBy { get; set; }

    /// <summary>The concurrency token; every change adds one.</summary>
    public int Version { get; set; }

    /// <summary>Set when a code role is no longer declared in code.</summary>
    public DateTimeOffset? CodeRemovedAt { get; set; }

    public List<AdminRolePermission> Permissions { get; } = [];
}

/// <summary>A row of <c>admin.role_permissions</c>: a permission of a code or custom role.</summary>
internal sealed class AdminRolePermission
{
    public Guid RoleId { get; set; }

    public required string Permission { get; set; }
}

/// <summary>A row of <c>admin.admin_roles</c>: a role of an admin account.</summary>
internal sealed class AdminRoleAssignment
{
    public Guid AdminId { get; set; }

    public Guid RoleId { get; set; }

    public AdminRole? Role { get; set; }

    public DateTimeOffset AssignedAt { get; set; }

    /// <summary>The actor ID that assigned the role.</summary>
    public required string AssignedBy { get; set; }
}

/// <summary>
/// The one row of <c>admin.code_role_sync</c>: the last sync that wrote the code roles. A sync from a
/// process that started before <see cref="ProcessStartedAt"/> does not write (rolling deploys).
/// </summary>
internal sealed class AdminCodeRoleSyncState
{
    /// <summary>The row key; always <see cref="SingleRowId"/>.</summary>
    public const int SingleRowId = 1;

    public int Id { get; set; } = SingleRowId;

    /// <summary>When the process of the writing sync started.</summary>
    public DateTimeOffset ProcessStartedAt { get; set; }

    /// <summary>The hash of the code role set that the sync wrote.</summary>
    public required string RolesHash { get; set; }

    public DateTimeOffset SyncedAt { get; set; }
}
