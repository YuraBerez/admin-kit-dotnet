using AdminKit.Data;

namespace AdminKit.Roles;

/// <summary>The audit actions of role management. The names are what the audit table stores.</summary>
internal static class AdminRoleAuditActions
{
    public const string Create = "roles.create";

    public const string Update = "roles.update";

    public const string Delete = "roles.delete";

    public const string Convert = "roles.convert";

    /// <summary>A code role inserted, changed or marked removed by the sync (actor <c>system:role-sync</c>).</summary>
    public const string Sync = "roles.sync";

    public const string Assign = "admins.roles.assign";
}

/// <summary>A role as an audit entry shows it before or after a change.</summary>
/// <param name="Name">The role name.</param>
/// <param name="Description">The description.</param>
/// <param name="Kind">One of <see cref="AdminRoleKinds"/>.</param>
/// <param name="Permissions">The stored permissions, sorted.</param>
internal sealed record AdminRoleSnapshot(string Name, string? Description, string Kind, IReadOnlyList<string> Permissions)
{
    public static AdminRoleSnapshot Of(AdminRole role)
    {
        ArgumentNullException.ThrowIfNull(role);
        return new AdminRoleSnapshot(role.Name, role.Description, role.Kind,
            [.. role.Permissions.Select(p => p.Permission).Order(StringComparer.Ordinal)]);
    }
}

/// <summary>A change of one role.</summary>
/// <param name="Action">One of <see cref="AdminRoleAuditActions"/> except <see cref="AdminRoleAuditActions.Assign"/>.</param>
/// <param name="Actor">The admin, or <c>system:role-sync</c>.</param>
/// <param name="RoleId">The role.</param>
/// <param name="RoleName">The role name (after the change; before it for a delete).</param>
/// <param name="Before">The role before the change; null for a create or a sync insert.</param>
/// <param name="After">The role after the change; null for a delete.</param>
internal sealed record AdminRoleChange(string Action, AdminActor Actor, Guid RoleId, string RoleName, AdminRoleSnapshot? Before, AdminRoleSnapshot? After);

/// <summary>A change of the roles of one admin (action <see cref="AdminRoleAuditActions.Assign"/>).</summary>
/// <param name="Actor">The admin that changed them.</param>
/// <param name="AdminId">The admin whose roles changed.</param>
/// <param name="Before">The role names before, sorted.</param>
/// <param name="After">The role names after, sorted.</param>
internal sealed record AdminRoleAssignmentChange(AdminActor Actor, Guid AdminId, IReadOnlyList<string> Before, IReadOnlyList<string> After);

/// <summary>
/// Writes the audit entries of role management in the caller's unit of work, so the change and its
/// entry commit together. <c>AdminRoleAuditHook</c> writes them to the audit table.
/// </summary>
internal interface IAdminRoleAuditHook
{
    Task OnRoleChangedAsync(AdminRoleChange change, CancellationToken cancellationToken);

    Task OnRolesAssignedAsync(AdminRoleAssignmentChange change, CancellationToken cancellationToken);
}

/// <summary>Writes nothing: for unit tests that build the role services without a database.</summary>
internal sealed class NoOpAdminRoleAuditHook : IAdminRoleAuditHook
{
    public Task OnRoleChangedAsync(AdminRoleChange change, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRolesAssignedAsync(AdminRoleAssignmentChange change, CancellationToken cancellationToken) => Task.CompletedTask;
}
