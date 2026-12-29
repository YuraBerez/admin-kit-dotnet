using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Roles;
using AdminKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Accounts;

/// <summary>An active session of an admin, for the sessions list.</summary>
/// <param name="Id">The session ID.</param>
/// <param name="Device">A short browser and system text.</param>
/// <param name="Ip">The sign-in address with its host part cleared, or null.</param>
/// <param name="CreatedAt">The sign-in time.</param>
/// <param name="LastSeenAt">The last request, to the minute.</param>
/// <param name="IsCurrent">True for the session of the caller.</param>
internal sealed record AdminSessionSummary(Guid Id, string Device, string? Ip, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, bool IsCurrent);

/// <summary>
/// The sessions list and the forced sign-out. The own sessions need only a signed-in admin; the
/// sessions of another admin need <c>admins.manage</c> and, to end them, a permission set that
/// covers the target's (rule A3, as for every action on another admin). An ended session is
/// rejected at its next request (<see cref="AdminSessionValidator"/>): at once on this instance,
/// within <see cref="AdminSessionCache.Lifetime"/> on another. Each end writes an audit entry.
/// </summary>
internal interface IAdminSessionService
{
    /// <summary>The active sessions of <paramref name="adminId"/> (null: the caller), the newest first.</summary>
    Task<IReadOnlyList<AdminSessionSummary>> ListAsync(Guid? adminId = null, CancellationToken cancellationToken = default);

    /// <summary>Ends one session. The current session of the caller is refused: signing out is the sign-out link.</summary>
    Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends every active session of <paramref name="adminId"/> (null: the caller), except the current
    /// session of the caller. Returns the number of ended sessions.
    /// </summary>
    Task<int> RevokeAllAsync(Guid? adminId = null, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
internal sealed class AdminSessionService(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    AdminRoleAccess access,
    AdminContext context,
    AdminSessionCache cache,
    IAdminAuditLog audit,
    IOptions<AdminKitOptions> options,
    TimeProvider time) : IAdminSessionService
{
    public Task<IReadOnlyList<AdminSessionSummary>> ListAsync(Guid? adminId = null, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync<IReadOnlyList<AdminSessionSummary>>(async ct =>
        {
            var (caller, target) = await EnsureAsync(adminId, write: false, ct).ConfigureAwait(false);
            var current = caller == target ? AdminClaims.GetSessionId(context.User) : null;
            var db = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                var rows = await Active(db, target).OrderByDescending(s => s.CreatedAt)
                    .Select(s => new { s.Id, s.Device, s.IpSummary, s.CreatedAt, s.LastSeenAt }).ToListAsync(ct).ConfigureAwait(false);
                return rows.Select(s => new AdminSessionSummary(s.Id, s.Device, s.IpSummary, s.CreatedAt, s.LastSeenAt, s.Id == current)).ToList();
            }
        }, cancellationToken);

    public Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            var db = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                var now = time.GetUtcNow();
                var owner = await db.Sessions.AsNoTracking().Where(s => s.Id == sessionId && s.RevokedAt == null && s.ExpiresAt > now)
                    .Select(s => (Guid?)s.AdminId).SingleOrDefaultAsync(ct).ConfigureAwait(false);
                if (owner is not { } adminId)
                {
                    throw new AdminAccountException(AdminAccountError.SessionNotFound, "The session is not active.");
                }

                var (caller, _) = await EnsureAsync(adminId, write: true, ct).ConfigureAwait(false);
                if (sessionId == AdminClaims.GetSessionId(context.User))
                {
                    throw new AdminAccountException(AdminAccountError.CurrentSession, "The current session ends with sign out.");
                }

                var rows = await db.Sessions.Where(s => s.Id == sessionId && s.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedBy, caller.ToString()), ct).ConfigureAwait(false);
                if (rows != 1)
                {
                    throw new AdminAccountException(AdminAccountError.SessionNotFound, "The session is not active.");
                }

                await audit.WriteAsync(new AdminAuditEntry("admins.session.revoke", "admin", adminId.ToString(), After: new { SessionId = sessionId }, Reason: adminId == caller ? "own" : "other"), ct).ConfigureAwait(false);
                ForgetAfterCommit([sessionId]);
                return true;
            }
        }, cancellationToken);

    public Task<int> RevokeAllAsync(Guid? adminId = null, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            var (caller, target) = await EnsureAsync(adminId, write: true, ct).ConfigureAwait(false);
            var keep = caller == target ? AdminClaims.GetSessionId(context.User) : null;
            var db = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                var now = time.GetUtcNow();
                var ids = await Active(db, target).Where(s => s.Id != keep).Select(s => s.Id).ToListAsync(ct).ConfigureAwait(false);
                if (ids.Count == 0)
                {
                    return 0;
                }

                var rows = await db.Sessions.Where(s => ids.Contains(s.Id) && s.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedBy, caller.ToString()), ct).ConfigureAwait(false);
                await audit.WriteAsync(new AdminAuditEntry("admins.session.revoke_all", "admin", target.ToString(), After: new { Count = rows }), ct).ConfigureAwait(false);
                ForgetAfterCommit(ids);
                return rows;
            }
        }, cancellationToken);

    // The caller and the admin whose sessions the call is about. The own sessions need only a signed-in
    // admin. Another admin's need admins.manage; a write also needs the target's set to be covered (A3).
    private async Task<(Guid Caller, Guid Target)> EnsureAsync(Guid? adminId, bool write, CancellationToken cancellationToken)
    {
        if (context.Actor.Kind != AdminActorKind.Admin || !Guid.TryParse(context.Actor.Id, out var caller))
        {
            throw new AdminForbiddenException(AdminKitPermissions.AdminsManage, AdminForbiddenReason.NotSignedIn);
        }

        var target = adminId ?? caller;
        if (target == caller)
        {
            return (caller, target);
        }

        var callerSet = await access.EnsureCallerAsync(AdminKitPermissions.AdminsManage, cancellationToken).ConfigureAwait(false);
        if (write)
        {
            access.EnsureSubset(await access.SetOfAdminAsync(target, cancellationToken).ConfigureAwait(false), callerSet.Set, "A3");
        }

        return (caller, target);
    }

    // Sessions that a cookie can still use: not revoked, not expired, not idle for longer than the
    // idle timeout (plus the minute that last_seen_at is rounded to), and on the admin's current stamp.
    private IQueryable<AdminSession> Active(AdminKitDbContext db, Guid adminId)
    {
        var now = time.GetUtcNow();
        var seenAfter = now - options.Value.Session.IdleTimeout - AdminSessionRegistry.TouchInterval;
        return from s in db.Sessions
               join a in db.Admins on s.AdminId equals a.Id
               where s.AdminId == adminId && s.RevokedAt == null && s.ExpiresAt > now && s.LastSeenAt > seenAfter
                   && a.IsActive && s.SecurityStamp == a.SecurityStamp
               select s;
    }

    private void ForgetAfterCommit(IReadOnlyCollection<Guid> sessionIds)
    {
        if (unitOfWork.Current is { } unit)
        {
            unit.OnCommitted(() => cache.Forget(sessionIds));
        }
        else
        {
            cache.Forget(sessionIds);
        }
    }
}
