using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Auth;

/// <summary>
/// Renews the security stamp of an admin. A new stamp ends every other session and circuit of the
/// admin at its next check. Callers: password and MFA changes, deactivate, "sign out everywhere"
/// and role assignment changes (#5).
/// </summary>
internal interface IAdminSecurityStamp
{
    /// <summary>
    /// Writes a new stamp in the active unit of work, so the stamp and the change that caused it
    /// commit together.
    /// </summary>
    /// <exception cref="InvalidOperationException">No unit of work is active.</exception>
    Task RenewAsync(Guid adminId, CancellationToken cancellationToken);
}

/// <inheritdoc />
internal sealed class AdminSecurityStamp(AdminUnitOfWork unitOfWork, AdminDbContextFactory contexts) : IAdminSecurityStamp
{
    public async Task RenewAsync(Guid adminId, CancellationToken cancellationToken)
    {
        if (unitOfWork.Current is null)
        {
            throw new InvalidOperationException("The security stamp is renewed only inside IAdminUnitOfWork.ExecuteAsync, with the change that causes it.");
        }

        var stamp = AdminSecrets.CreateSecurityStamp();
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await context.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(
                s => s.SetProperty(a => a.SecurityStamp, stamp).SetProperty(a => a.Version, a => a.Version + 1),
                cancellationToken).ConfigureAwait(false);
        }
    }
}
