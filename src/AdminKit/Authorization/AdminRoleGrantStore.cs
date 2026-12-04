using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Authorization;

/// <summary>A role of an admin with its stored permissions.</summary>
internal sealed record AdminRoleGrant(Guid RoleId, string Kind, IReadOnlyList<string> Permissions);

/// <summary>Reads the roles of an admin. Inside a unit of work it reads in that transaction.</summary>
internal interface IAdminRoleGrantStore
{
    Task<IReadOnlyList<AdminRoleGrant>> GetGrantsAsync(Guid adminId, CancellationToken cancellationToken);
}

/// <summary>The database implementation of <see cref="IAdminRoleGrantStore"/>.</summary>
internal sealed class AdminRoleGrantStore(AdminDbContextFactory factory) : IAdminRoleGrantStore
{
    public async Task<IReadOnlyList<AdminRoleGrant>> GetGrantsAsync(Guid adminId, CancellationToken cancellationToken)
    {
        var context = await factory.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // A deactivated admin has no permissions.
            var rows = await context.RoleAssignments.AsNoTracking()
                .Where(a => a.AdminId == adminId && context.Admins.Any(admin => admin.Id == a.AdminId && admin.IsActive))
                .Select(a => new
                {
                    a.Role!.Id,
                    a.Role.Kind,
                    Permissions = a.Role.Permissions.Select(p => p.Permission).ToList(),
                })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return [.. rows.Select(r => new AdminRoleGrant(r.Id, r.Kind, r.Permissions))];
        }
    }
}
