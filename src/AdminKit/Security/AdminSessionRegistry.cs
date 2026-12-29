using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Security;

/// <summary>
/// The stored sessions (<c>admin.admin_sessions</c>) as the cookie sees them: a session starts at a
/// sign-in, is checked at every request and ends when its row is revoked or expires. An interface,
/// so unit tests need no database.
/// </summary>
internal interface IAdminSessionRegistry
{
    /// <summary>
    /// True when the row exists for this session ID and this admin, is not revoked and has not expired.
    /// A session ID paired with another admin's ID is not active. Also keeps <c>last_seen_at</c> current.
    /// </summary>
    Task<bool> IsActiveAsync(Guid sessionId, Guid adminId, CancellationToken cancellationToken);

    /// <summary>Writes the row of a new session and removes old rows of the admin.</summary>
    Task StartAsync(AdminSessionStart start, CancellationToken cancellationToken);

    /// <summary>
    /// Moves a live session to a new security stamp (the session survived a change of its own account).
    /// False when the session is revoked, expired or gone.
    /// </summary>
    Task<bool> ContinueAsync(Guid sessionId, string stamp, CancellationToken cancellationToken);
}

/// <summary>The values of a new session.</summary>
internal sealed record AdminSessionStart(Guid Id, Guid AdminId, string Stamp, string Device, string? IpSummary, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <inheritdoc />
internal sealed class AdminSessionRegistry(AdminDbContextFactory contexts, AdminSessionCache cache, TimeProvider time) : IAdminSessionRegistry
{
    /// <summary>The row's <c>last_seen_at</c> moves at most this often.</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

    /// <summary>Revoked and expired rows stay this long, then the next sign-in of the admin removes them.</summary>
    private static readonly TimeSpan Retention = TimeSpan.FromDays(1);

    public async Task<bool> IsActiveAsync(Guid sessionId, Guid adminId, CancellationToken cancellationToken)
    {
        if (cache.TryGet(sessionId, adminId, out var cached))
        {
            return cached;
        }

        var generation = cache.Generation;
        var now = time.GetUtcNow();
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var row = await context.Sessions.AsNoTracking().Where(s => s.Id == sessionId && s.AdminId == adminId)
                .Select(s => new { s.RevokedAt, s.ExpiresAt, s.LastSeenAt })
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var active = row is { RevokedAt: null } && row.ExpiresAt > now;
            if (active && now - row!.LastSeenAt >= TouchInterval)
            {
                var stale = now - TouchInterval;
                await context.Sessions.Where(s => s.Id == sessionId && s.AdminId == adminId && s.LastSeenAt < stale)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, now), cancellationToken).ConfigureAwait(false);
            }

            cache.Store(sessionId, adminId, active, generation);
            return active;
        }
    }

    public async Task StartAsync(AdminSessionStart start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        var now = time.GetUtcNow();
        var old = now - Retention;
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await context.Sessions.Where(s => s.AdminId == start.AdminId && (s.ExpiresAt < old || s.RevokedAt != null && s.RevokedAt < old))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            context.Sessions.Add(new AdminSession
            {
                Id = start.Id,
                AdminId = start.AdminId,
                SecurityStamp = start.Stamp,
                CreatedAt = start.CreatedAt,
                LastSeenAt = now,
                ExpiresAt = start.ExpiresAt,
                Device = start.Device,
                IpSummary = start.IpSummary,
            });
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<bool> ContinueAsync(Guid sessionId, string stamp, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var rows = await context.Sessions.Where(s => s.Id == sessionId && s.RevokedAt == null && s.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SecurityStamp, stamp).SetProperty(x => x.LastSeenAt, now), cancellationToken).ConfigureAwait(false);
            return rows == 1;
        }
    }
}
