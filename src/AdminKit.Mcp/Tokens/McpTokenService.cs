using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Roles;
using AdminKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Mcp.Tokens;

/// <summary>
/// Issue, list and revoke MCP tokens for the admin of the scope (ADR-0024). Every call needs a cookie
/// principal: a token principal (it has <c>adminkit:tid</c>) cannot make, extend, list or revoke tokens.
/// </summary>
internal sealed class McpTokenService(
    AdminContext context,
    IAdminAuthorization authorization,
    AdminRoleAccess access,
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    IAdminAuditLog audit,
    McpTokenCache cache,
    AdminMcpOptions mcpOptions,
    IOptions<AdminKitOptions> options,
    TimeProvider time) : IMcpTokenService
{
    /// <summary>The most usable tokens of one admin.</summary>
    public const int MaxActiveTokens = 10;

    public const string CreateAction = "adminkit_mcp.token.create";

    public const string RevokeAction = "adminkit_mcp.token.revoke";

    public IReadOnlyList<McpTokenLifetime> Lifetimes =>
        [.. Enum.GetValues<McpTokenLifetime>().Where(l => TimeSpan.FromDays((int)l) <= mcpOptions.MaxTokenLifetime).Order()];

    public DateTimeOffset? MfaUntilFor(McpTokenLifetime lifetime)
    {
        var now = time.GetUtcNow();
        return MfaUntil(context.User, now, now + TimeSpan.FromDays((int)lifetime));
    }

    public Task<McpTokenIssued> IssueAsync(McpTokenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var caller = CookieCaller(McpPermissions.Use);
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > AdminMcpToken.NameMaxLength || name.Any(char.IsControl))
        {
            throw new McpTokenException(McpTokenException.NameInvalid);
        }

        if (!Enum.IsDefined(request.Lifetime) || !Lifetimes.Contains(request.Lifetime))
        {
            throw new McpTokenException(McpTokenException.LifetimeNotAllowed);
        }

        var sessionStamp = context.User.FindFirst(AdminClaims.Stamp)?.Value;
        var user = context.User;
        return unitOfWork.ExecuteAsync(async ct =>
        {
            await authorization.EnsurePermissionAsync(McpPermissions.Use, ct).ConfigureAwait(false);
            var db = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                // The row lock holds to the commit: a stale session cannot issue, and two parallel issues
                // count one after the other (PostgreSQL FOR UPDATE, SQL Server UPDLOCK, SQLite BEGIN IMMEDIATE).
                var row = (await db.Dialect.ForUpdate<AdminAccount>(db, (nameof(AdminAccount.Id), caller)).AsNoTracking().ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault();
                if (row is null || !row.IsActive || !AdminSignInService.SameStamp(row.SecurityStamp, sessionStamp))
                {
                    throw new McpTokenException(McpTokenException.SessionEnded);
                }

                var tokenStamp = row.TokenStamp;
                if (tokenStamp is null)
                {
                    tokenStamp = AdminSecrets.CreateSecurityStamp();
                    await db.Admins.Where(a => a.Id == caller).ExecuteUpdateAsync(s => s.SetProperty(a => a.TokenStamp, tokenStamp), ct).ConfigureAwait(false);
                }

                var now = time.GetUtcNow();
                if (await CountUsableAsync(db, caller, tokenStamp, now, ct).ConfigureAwait(false) >= MaxActiveTokens)
                {
                    throw new McpTokenException(McpTokenException.TooManyTokens);
                }

                var (token, hash, prefix) = McpTokenFormat.Create();
                var expiresAt = now + TimeSpan.FromDays((int)request.Lifetime);
                var mfaUntil = MfaUntil(user, now, expiresAt);
                var id = Guid.CreateVersion7(now);
                db.McpTokens.Add(new AdminMcpToken
                {
                    Id = id,
                    AdminId = caller,
                    Name = name,
                    TokenHash = hash,
                    Prefix = prefix,
                    TokenStamp = tokenStamp,
                    ReadOnly = request.ReadOnly,
                    MfaUntil = mfaUntil,
                    CreatedAt = now,
                    ExpiresAt = expiresAt,
                });
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await audit.WriteAsync(
                    new AdminAuditEntry(CreateAction, "admin", caller.ToString(), After: new { Id = id, Name = name, Prefix = prefix, ExpiresAt = expiresAt, request.ReadOnly, MfaUntil = mfaUntil }),
                    ct).ConfigureAwait(false);
                return new McpTokenIssued(id, token, prefix, expiresAt, mfaUntil, request.ReadOnly);
            }
        }, cancellationToken);
    }

    public Task<IReadOnlyList<McpTokenSummary>> ListAsync(Guid? adminId, CancellationToken cancellationToken)
    {
        var caller = CookieCaller(McpPermissions.Use);
        var target = adminId ?? caller;
        return unitOfWork.ExecuteAsync<IReadOnlyList<McpTokenSummary>>(async ct =>
        {
            await authorization.EnsurePermissionAsync(target == caller ? McpPermissions.Use : McpPermissions.ManageTokens, ct).ConfigureAwait(false);
            var db = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                var now = time.GetUtcNow();
                var rows = await (from t in db.McpTokens.AsNoTracking()
                                  join a in db.Admins.AsNoTracking() on t.AdminId equals a.Id
                                  where t.AdminId == target && t.RevokedAt == null && a.TokenStamp != null && t.TokenStamp == a.TokenStamp
                                  select t).ToListAsync(ct).ConfigureAwait(false);
                return rows.Where(t => Usable(t, now))
                    .OrderByDescending(t => t.CreatedAt)
                    .Select(t => new McpTokenSummary(t.Id, t.Name, t.Prefix, t.ReadOnly, t.MfaUntil, t.CreatedAt, t.ExpiresAt, t.LastUsedAt, t.LastUsedIp))
                    .ToList();
            }
        }, cancellationToken);
    }

    public Task RevokeAsync(Guid tokenId, CancellationToken cancellationToken)
    {
        var caller = CookieCaller(McpPermissions.ManageTokens);
        return unitOfWork.ExecuteAsync(async ct =>
        {
            var db = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                var row = await db.McpTokens.AsNoTracking().Where(t => t.Id == tokenId)
                    .Select(t => new { t.AdminId, t.Name, t.Prefix, t.RevokedAt }).SingleOrDefaultAsync(ct).ConfigureAwait(false)
                    ?? throw new McpTokenException(McpTokenException.NotFound);

                // An own revoke only removes access, so it needs no permission. Another admin's: the sensitive
                // manage permission and rule A3 (the caller's permissions cover the target's).
                if (row.AdminId != caller)
                {
                    var callerSet = await access.EnsureCallerAsync(McpPermissions.ManageTokens, ct).ConfigureAwait(false);
                    access.EnsureSubset(await access.SetOfAdminAsync(row.AdminId, ct).ConfigureAwait(false), callerSet.Set, "A3");
                }

                if (row.RevokedAt is not null)
                {
                    return false;
                }

                var now = time.GetUtcNow();
                var changed = await db.McpTokens.Where(t => t.Id == tokenId && t.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedBy, caller.ToString()), ct).ConfigureAwait(false);
                if (changed != 1)
                {
                    return false;
                }

                await audit.WriteAsync(
                    new AdminAuditEntry(RevokeAction, "admin", row.AdminId.ToString(), After: new { Id = tokenId, row.Name, row.Prefix }, Reason: row.AdminId == caller ? "own" : "other"),
                    ct).ConfigureAwait(false);
                unitOfWork.Current!.OnCommitted(() => cache.Forget(tokenId));
                return true;
            }
        }, cancellationToken);
    }

    // The ID of a cookie admin; a token principal or no admin is refused.
    private Guid CookieCaller(string permission)
    {
        var identity = AdminSessionClaims.AdminIdentity(context.User);
        if (identity is null || identity.FindFirst(AdminClaims.TokenId) is not null
            || AdminClaims.GetAdminId(context.User) is not { } caller)
        {
            throw new AdminForbiddenException(permission, AdminForbiddenReason.NotSignedIn);
        }

        return caller;
    }

    // Usable tokens on the current token stamp: not revoked, not expired, not idle. Time rules in memory.
    private async Task<int> CountUsableAsync(AdminKitDbContext db, Guid adminId, string tokenStamp, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var rows = await db.McpTokens.AsNoTracking()
            .Where(t => t.AdminId == adminId && t.RevokedAt == null && t.TokenStamp == tokenStamp)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count(t => Usable(t, now));
    }

    private bool Usable(AdminMcpToken token, DateTimeOffset now) =>
        token.RevokedAt is null && now < token.ExpiresAt && !McpTokenReasons.IsIdle(token.LastUsedAt, token.CreatedAt, now, mcpOptions.TokenIdleTimeout);

    // MFA-grade only from an MFA session, and never after the end of that session: the absolute limit counts
    // from the sign-in time of the cookie (adminkit:auth_time), so a token issued late in a session does not
    // carry the MFA proof past the session that made it. Not after the expiry either. No sign-in time, or a
    // session that already ended: not MFA-grade (fail closed).
    private DateTimeOffset? MfaUntil(System.Security.Claims.ClaimsPrincipal user, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        if (!AdminClaims.IsMfa(user) || AdminClaims.GetAuthTime(user) is not { } signedIn)
        {
            return null;
        }

        var absolute = options.Value.Session.AbsoluteTimeout;
        var until = Min(Min(signedIn + absolute, now + absolute), expiresAt);
        return until > now ? until : null;
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
}
