using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Auth;

/// <summary>
/// The SuperAdmin role as the account code needs it (create the first admin, the setup token).
/// The roles tables come with the permissions feature (#5); it replaces this registration with
/// an implementation on <c>admin_roles</c>. Both methods run inside the caller's unit of work.
/// </summary>
internal interface IAdminSuperAdminRole
{
    /// <summary>Gives <paramref name="adminId"/> the SuperAdmin role.</summary>
    Task AssignAsync(Guid adminId, string assignedBy, CancellationToken cancellationToken);

    /// <summary>True when at least one active admin has the SuperAdmin role.</summary>
    Task<bool> AnyActiveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Until the roles tables exist, there are no roles and no permission checks, so every active
/// admin counts as a SuperAdmin and an assignment has nothing to write.
/// </summary>
internal sealed class AdminSuperAdminRoleWithoutRoles(AdminDbContextFactory contexts) : IAdminSuperAdminRole
{
    public Task AssignAsync(Guid adminId, string assignedBy, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<bool> AnyActiveAsync(CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await context.Admins.AnyAsync(a => a.IsActive, cancellationToken).ConfigureAwait(false);
        }
    }
}
