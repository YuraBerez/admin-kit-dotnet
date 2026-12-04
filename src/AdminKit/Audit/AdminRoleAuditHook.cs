using System.Globalization;
using AdminKit.Roles;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Audit;

/// <summary>
/// Writes the audit entries of role management, role assignments and the code-role sync to
/// <c>admin.audit_entries</c>, in the caller's unit of work: a rollback of the change removes its
/// entry too. <c>before</c> and <c>after</c> are the role snapshots (an assignment: the role names).
/// </summary>
internal sealed class AdminRoleAuditHook(AdminAuditWriter writer, IHttpContextAccessor accessor) : IAdminRoleAuditHook
{
    public const string RoleTarget = "role";

    public const string AdminTarget = "admin";

    public Task OnRoleChangedAsync(AdminRoleChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        return WriteAsync(change.Actor, new AdminAuditEntry(change.Action, RoleTarget, Id(change.RoleId), change.Before, change.After), cancellationToken);
    }

    public Task OnRolesAssignedAsync(AdminRoleAssignmentChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        return WriteAsync(change.Actor, new AdminAuditEntry(
            AdminRoleAuditActions.Assign, AdminTarget, Id(change.AdminId), new { Roles = change.Before }, new { Roles = change.After }), cancellationToken);
    }

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private async Task WriteAsync(AdminActor actor, AdminAuditEntry entry, CancellationToken cancellationToken)
    {
        var (ip, correlationId) = AdminAuditRequest.Of(accessor);
        await writer.WriteAsync(actor, entry, ip, correlationId, cancellationToken).ConfigureAwait(false);
    }
}
