using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Security;

/// <summary>The stored session state of an admin: what the stamp check compares.</summary>
internal sealed record AdminSessionState(string SecurityStamp, bool IsActive);

/// <summary>Loads <see cref="AdminSessionState"/>. An interface, so unit tests need no database.</summary>
internal interface IAdminSessionStore
{
    /// <summary>The state of the admin, or null when the admin does not exist.</summary>
    Task<AdminSessionState?> FindAsync(Guid adminId, CancellationToken cancellationToken);
}

/// <inheritdoc />
internal sealed class AdminSessionStore(AdminDbContextFactory contexts) : IAdminSessionStore
{
    public async Task<AdminSessionState?> FindAsync(Guid adminId, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await context.Admins.AsNoTracking()
                .Where(a => a.Id == adminId)
                .Select(a => new AdminSessionState(a.SecurityStamp, a.IsActive))
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>The result of a session check.</summary>
/// <param name="IsValid">False: the session ends.</param>
/// <param name="CheckedAt">Set when the stamp was checked now; the caller stores it as the new check time.</param>
internal readonly record struct AdminSessionCheck(bool IsValid, DateTimeOffset? CheckedAt)
{
    public static AdminSessionCheck Rejected => new(false, null);
}

/// <summary>
/// The session rules of a request (cookie <c>OnValidatePrincipal</c>) and of a circuit (its timer):
/// the absolute limit from <see cref="AdminClaims.AuthTime"/>; with <see cref="AdminMfaPolicy.Required"/>
/// an <c>mfa</c> claim; an active stored session (<see cref="IAdminSessionRegistry"/>); and, at most once per <see cref="AdminSessionOptions.SecurityStampValidationInterval"/>,
/// the stored stamp and the active state.
/// </summary>
internal sealed class AdminSessionValidator(IAdminSessionStore store, IAdminSessionRegistry registry, IOptions<AdminKitOptions> options, TimeProvider time)
{
    public async Task<AdminSessionCheck> ValidateAsync(ClaimsPrincipal user, DateTimeOffset? lastCheck, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var o = options.Value;
        var now = time.GetUtcNow();

        if (AdminClaims.GetAuthTime(user) is not { } authTime || now - authTime > o.Session.AbsoluteTimeout || authTime > now + TimeSpan.FromMinutes(5))
        {
            return AdminSessionCheck.Rejected;
        }

        if (o.Mfa == AdminMfaPolicy.Required && !AdminClaims.IsMfa(user))
        {
            return AdminSessionCheck.Rejected;
        }

        // Every request: the stored session must be active (a revoke ends it now; the registry caches
        // the answer for a few seconds). A cookie without a session ID is from before sessions were
        // stored and ends here.
        // The row must belong to the admin of the cookie. A cookie without a readable admin ID asks
        // for the empty ID, which no row has: it fails closed.
        if (AdminClaims.GetSessionId(user) is not { } sessionId
            || !await registry.IsActiveAsync(sessionId, AdminClaims.GetAdminId(user) ?? Guid.Empty, cancellationToken).ConfigureAwait(false))
        {
            return AdminSessionCheck.Rejected;
        }

        var interval = o.Session.SecurityStampValidationInterval;
        if (lastCheck is { } last && last <= now && now - last < interval)
        {
            return new AdminSessionCheck(true, null);
        }

        if (AdminClaims.GetAdminId(user) is not { } adminId || user.FindFirstValue(AdminClaims.Stamp) is not { } stamp)
        {
            return AdminSessionCheck.Rejected;
        }

        var state = await store.FindAsync(adminId, cancellationToken).ConfigureAwait(false);
        if (state is null || !state.IsActive
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(stamp), Encoding.UTF8.GetBytes(state.SecurityStamp)))
        {
            return AdminSessionCheck.Rejected;
        }

        return new AdminSessionCheck(true, now);
    }
}
