using System.Security.Claims;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Security;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tokens;

/// <summary>
/// The database re-check of a token principal before a write or a reveal. It reads the token row by
/// <c>adminkit:tid</c> and the token stamp and the active flag of the admin with no cache, so a revoke or a
/// stamp change on another instance takes effect at once for writes and reveals.
/// </summary>
internal sealed class McpTokenCheck(AdminDbContextFactory contexts, TimeProvider time) : IMcpTokenCheck
{
    public async Task<McpTokenRefusal?> CheckAsync(ClaimsPrincipal user, McpTokenUse use, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (AdminSessionClaims.AdminIdentity(user) is not { } identity
            || !Guid.TryParse(identity.FindFirst(AdminClaims.TokenId)?.Value, out var tokenId)
            || !Guid.TryParse(identity.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var adminId))
        {
            return McpTokenRefusal.NotToken;
        }

        var db = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var row = await (from t in db.McpTokens.AsNoTracking()
                             join a in db.Admins.AsNoTracking() on t.AdminId equals a.Id
                             where t.Id == tokenId && t.AdminId == adminId
                             select new { t.RevokedAt, t.ExpiresAt, t.TokenStamp, t.ReadOnly, AdminStamp = a.TokenStamp, a.IsActive })
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                return McpTokenRefusal.NotToken;
            }

            if (row.RevokedAt is not null)
            {
                return McpTokenRefusal.Revoked;
            }

            if (time.GetUtcNow() >= row.ExpiresAt)
            {
                return McpTokenRefusal.Expired;
            }

            if (!AdminSignInService.SameStamp(row.AdminStamp, row.TokenStamp))
            {
                return McpTokenRefusal.StampChanged;
            }

            if (!row.IsActive)
            {
                return McpTokenRefusal.AdminInactive;
            }

            return row.ReadOnly && use is McpTokenUse.Write or McpTokenUse.Reveal ? McpTokenRefusal.ReadOnly : null;
        }
    }
}
