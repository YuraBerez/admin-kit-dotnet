using AdminKit.Auth;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Authorization;

/// <summary>The SuperAdmin role on <c>admin_roles</c>, for the account commands of #4.</summary>
internal sealed class AdminSuperAdminRole(
    AdminDbContextFactory contexts,
    AdminUnitOfWork unitOfWork,
    AdminPermissionCache cache,
    TimeProvider time) : IAdminSuperAdminRole
{
    public async Task AssignAsync(Guid adminId, string assignedBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assignedBy);
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            if (await context.RoleAssignments.AnyAsync(a => a.AdminId == adminId && a.RoleId == AdminBuiltInRoleIds.SuperAdmin, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            context.RoleAssignments.Add(new AdminRoleAssignment
            {
                AdminId = adminId,
                RoleId = AdminBuiltInRoleIds.SuperAdmin,
                AssignedAt = time.GetUtcNow(),
                AssignedBy = assignedBy,
            });
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        cache.InvalidateAfterCommit(unitOfWork);
    }

    public async Task LockAsync(CancellationToken cancellationToken)
    {
        if (unitOfWork.Current is null)
        {
            throw new InvalidOperationException("The SuperAdmin role row is locked only inside IAdminUnitOfWork.ExecuteAsync, with the change that needs the lock.");
        }

        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await context.Roles.FromSql($"SELECT * FROM admin.roles WHERE id = {AdminBuiltInRoleIds.SuperAdmin} FOR UPDATE").AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<bool> AnyActiveAsync(CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await context.RoleAssignments.AnyAsync(
                a => a.RoleId == AdminBuiltInRoleIds.SuperAdmin && context.Admins.Any(admin => admin.Id == a.AdminId && admin.IsActive),
                cancellationToken).ConfigureAwait(false);
        }
    }
}
