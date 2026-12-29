using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Auth;

/// <summary>
/// Renews the stamps of an admin. A new security stamp ends every other session and circuit of the
/// admin at its next check. A new token stamp ends every MCP token of the admin (ADR-0024).
/// Callers of <see cref="RenewAsync"/>: password and MFA changes, recovery codes, deactivate and
/// reactivate, "sign out everywhere", a reset link and role assignment changes (#5). Only the plain
/// sign-out calls <see cref="RenewSessionsAsync"/>.
/// </summary>
internal interface IAdminSecurityStamp
{
    /// <summary>
    /// Writes a new security stamp and a new token stamp in the active unit of work, so the stamps
    /// and the change that caused them commit together. A new caller ends the MCP tokens by default
    /// (fail closed).
    /// </summary>
    /// <exception cref="InvalidOperationException">No unit of work is active.</exception>
    Task RenewAsync(Guid adminId, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a new security stamp only, in the active unit of work: the sessions end, the MCP tokens
    /// stay. Only the plain sign-out uses it.
    /// </summary>
    /// <exception cref="InvalidOperationException">No unit of work is active.</exception>
    Task RenewSessionsAsync(Guid adminId, CancellationToken cancellationToken);
}

/// <inheritdoc />
internal sealed class AdminSecurityStamp(AdminUnitOfWork unitOfWork, AdminDbContextFactory contexts) : IAdminSecurityStamp
{
    public Task RenewAsync(Guid adminId, CancellationToken cancellationToken) => WriteAsync(adminId, tokens: true, cancellationToken);

    public Task RenewSessionsAsync(Guid adminId, CancellationToken cancellationToken) => WriteAsync(adminId, tokens: false, cancellationToken);

    private async Task WriteAsync(Guid adminId, bool tokens, CancellationToken cancellationToken)
    {
        if (unitOfWork.Current is null)
        {
            throw new InvalidOperationException("The security stamp is renewed only inside IAdminUnitOfWork.ExecuteAsync, with the change that causes it.");
        }

        var stamp = AdminSecrets.CreateSecurityStamp();
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            if (tokens)
            {
                var tokenStamp = AdminSecrets.CreateSecurityStamp();
                await context.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.SecurityStamp, stamp).SetProperty(a => a.TokenStamp, tokenStamp).SetProperty(a => a.Version, a => a.Version + 1),
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await context.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.SecurityStamp, stamp).SetProperty(a => a.Version, a => a.Version + 1),
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
