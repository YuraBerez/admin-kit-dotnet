using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using AdminKit.Audit;
using AdminKit.Auth;
using AdminKit.Data;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AdminKit.Mcp.Tokens;

/// <summary>The fixed reason codes of a refused token. No code carries the token or its hash.</summary>
internal static class McpTokenReasons
{
    public const string BadRequest = "bad_request";
    public const string Unknown = "unknown";
    public const string Expired = "expired";
    public const string Revoked = "revoked";
    public const string Idle = "idle";
    public const string Stamp = "stamp";
    public const string Inactive = "inactive";
    public const string RateLimited = "rate_limited";

    /// <summary>
    /// The refusal of a found row, or null when the token is usable now. The hash compare and the
    /// stamp compare are fixed time. The time rules run in memory with the <see cref="TimeProvider"/>,
    /// the same on the three providers. A lockout does not refuse (as for cookie sessions).
    /// </summary>
    public static string? Of(McpTokenState state, byte[] hash, DateTimeOffset now, TimeSpan idleTimeout)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(hash);
        if (!CryptographicOperations.FixedTimeEquals(state.Hash, hash))
        {
            return Unknown;
        }

        if (now >= state.ExpiresAt)
        {
            return Expired;
        }

        if (state.RevokedAt is not null)
        {
            return Revoked;
        }

        if (IsIdle(state.LastUsedAt, state.CreatedAt, now, idleTimeout))
        {
            return Idle;
        }

        if (!AdminSignInService.SameStamp(state.AdminTokenStamp, state.TokenStamp))
        {
            return Stamp;
        }

        return state.AdminActive ? null : Inactive;
    }

    /// <summary>True when the last use, or the creation of a token that was never used, is more than the idle timeout ago.</summary>
    public static bool IsIdle(DateTimeOffset? lastUsedAt, DateTimeOffset createdAt, DateTimeOffset now, TimeSpan idleTimeout) =>
        now - (lastUsedAt ?? createdAt) > idleTimeout;
}

/// <summary>
/// The bearer authenticator of the MCP endpoint (ADR-0024, "Token and authentication"). One request is
/// one call (the endpoint is stateless):
/// <list type="number">
/// <item>No <c>Authorization</c> header: no result (<c>401</c>), not counted.</item>
/// <item>Another scheme or a value that is not a token: a failure, counted; no database read.</item>
/// <item>A cached known token: the rules run in memory. A pass needs no limiter permit, so a valid cached
/// token passes also from a blocked address. A refusal is counted.</item>
/// <item>An uncached token: with no limiter permit left, <c>429</c> and no database read. Else one query:
/// an unknown hash is counted and not cached; a found row is cached, then the rules run.</item>
/// </list>
/// The principal has one <c>AdminKit</c> identity: <c>NameIdentifier</c>, <c>Name</c>, <c>adminkit:tid</c>,
/// <c>adminkit:via = mcp</c>, <c>adminkit:ro</c> for a read-only token, and <c>amr = mfa</c> only while
/// now is before <c>mfa_until</c>. It has no stamp claim and no <c>amr = pwd</c>, so core code that
/// compares a session stamp refuses it.
/// </summary>
internal sealed partial class McpTokenAuthenticator(
    McpTokenCache cache,
    McpAuthFailureLimiter limiter,
    McpRejectedAudit rejected,
    AdminDbContextFactory contexts,
    AdminMcpOptions options,
    TimeProvider time,
    ILogger<McpTokenAuthenticator> logger,
    McpTokenRequestState request) : IAdminMcpTokenAuthenticator
{
    /// <summary>The <see cref="HttpContext.Items"/> key of the wait when the limiter refused; the challenge answers <c>429</c>.</summary>
    public static readonly object RateLimitedKey = new();

    /// <summary>The interval of the last-use write: at most one write for each token in this time.</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

    public async Task<AuthenticateResult> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Request.Headers.TryGetValue("Authorization", out var header) || header.Count == 0)
        {
            return AuthenticateResult.NoResult();
        }

        var key = McpAuthFailureLimiter.KeyOf(context.Connection.RemoteIpAddress);
        var token = header.Count == 1 ? McpTokenFormat.FromHeader(header[0]) : null;
        if (token is null)
        {
            return Failed(context, key, McpTokenReasons.BadRequest);
        }

        var hash = McpTokenFormat.Hash(token);
        var now = time.GetUtcNow();
        if (!cache.TryGet(hash, out var state))
        {
            if (!limiter.CanTry(key, out var wait))
            {
                context.Items[RateLimitedKey] = wait;
                LogRefused(logger, McpTokenReasons.RateLimited);
                return AuthenticateResult.Fail(McpTokenReasons.RateLimited);
            }

            var generation = cache.Generation;
            var found = await FindAsync(hash, cancellationToken).ConfigureAwait(false);
            if (found is null)
            {
                return Failed(context, key, McpTokenReasons.Unknown);
            }

            cache.Store(found, generation);
            state = found;
        }

        if (McpTokenReasons.Of(state, hash, now, options.TokenIdleTimeout) is { } reason)
        {
            await rejected.WriteAsync(context, state, reason, cancellationToken).ConfigureAwait(false);
            return Failed(context, key, reason);
        }

        await TouchAsync(context, state, now, cancellationToken).ConfigureAwait(false);
        request.State = state;
        return AuthenticateResult.Success(new AuthenticationTicket(Principal(state, now), AdminMcpAuthentication.Scheme));
    }

    /// <summary>The principal of a usable token at <paramref name="now"/>.</summary>
    internal static ClaimsPrincipal Principal(McpTokenState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, state.AdminId.ToString()),
            new(ClaimTypes.Name, state.AdminName),
            new(AdminClaims.TokenId, state.Id.ToString()),
            new(AdminClaims.Via, AdminAuditValues.ViaMcp),
        ];
        if (state.ReadOnly)
        {
            claims.Add(new Claim(AdminMcpClaims.ReadOnly, "true"));
        }

        if (state.MfaUntil is { } until && now < until)
        {
            claims.Add(new Claim(AdminClaims.Amr, AdminClaims.Mfa));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme));
    }

    private AuthenticateResult Failed(HttpContext context, string key, string reason)
    {
        if (!limiter.Fail(key, out var wait))
        {
            context.Items[RateLimitedKey] = wait;
        }

        LogRefused(logger, reason);
        return AuthenticateResult.Fail(reason);
    }

    private async Task<McpTokenState?> FindAsync(byte[] hash, CancellationToken cancellationToken)
    {
        var db = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            return await (from t in db.McpTokens.AsNoTracking()
                          join a in db.Admins.AsNoTracking() on t.AdminId equals a.Id
                          where t.TokenHash == hash
                          select new McpTokenState(
                              t.Id, t.AdminId, a.DisplayName, t.Prefix, t.TokenHash, t.TokenStamp, t.ReadOnly, t.MfaUntil, t.CreatedAt,
                              t.ExpiresAt, t.LastUsedAt, t.RevokedAt, a.TokenStamp, a.IsActive, t.Name))
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // At most one write for each token in a minute, also with many instances: the update is conditional.
    // The time is kept to the minute. A failed write does not fail the request.
    private async Task TouchAsync(HttpContext context, McpTokenState state, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var stale = now - TouchInterval;
        if (state.LastUsedAt is { } last && last >= stale)
        {
            return;
        }

        var minute = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        var ip = AdminSessionText.Ip(context.Connection.RemoteIpAddress);
        try
        {
            var db = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                await db.McpTokens.Where(t => t.Id == state.Id && (t.LastUsedAt == null || t.LastUsedAt < stale))
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, minute).SetProperty(t => t.LastUsedIp, ip), cancellationToken)
                    .ConfigureAwait(false);
            }

            cache.Touched(state, minute);
        }
        catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException or InvalidOperationException or TimeoutException)
        {
            LogTouchFailed(logger, state.Id, ex.GetType().Name);
        }
    }

    [LoggerMessage(EventId = 2401, Level = LogLevel.Debug, Message = "AdminKit refused an MCP token: {Reason}.")]
    private static partial void LogRefused(ILogger logger, string reason);

    [LoggerMessage(EventId = 2402, Level = LogLevel.Warning, Message = "AdminKit could not write the last use of the MCP token {TokenId} ({Error}). The request continues.")]
    private static partial void LogTouchFailed(ILogger logger, Guid tokenId, string error);
}

/// <summary>
/// The audit entry <c>adminkit_mcp.token.rejected</c> of a known token that the rules refuse: the actor is
/// <c>system:mcp</c>, the target is the admin, <c>after</c> has the token ID, the prefix and the reason.
/// At most one entry for each token and reason in a minute on each instance, so a replay loop cannot
/// flood the log. An unknown hash gets no entry (no target).
/// </summary>
internal sealed partial class McpRejectedAudit(
    AdminUnitOfWork unitOfWork,
    AdminAuditWriter writer,
    TimeProvider time,
    ILogger<McpRejectedAudit> logger)
{
    public const string Action = "adminkit_mcp.token.rejected";

    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private static readonly AdminActor Actor = AdminActor.System("mcp");

    private readonly ConcurrentDictionary<(Guid TokenId, string Reason), DateTimeOffset> _last = new();

    public Task WriteAsync(HttpContext context, McpTokenState state, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(state);
        var correlationId = Activity.Current is { } activity ? activity.TraceId.ToString() : context.TraceIdentifier;
        return WriteAsync(context.Connection.RemoteIpAddress, correlationId, state.Id, state.AdminId, state.Prefix, reason, cancellationToken);
    }

    /// <summary>
    /// The entry of a database re-check refusal (the request pipeline). The <c>after</c> shape is the same as
    /// for the authenticator: <c>{ Id, Prefix, Reason }</c>; the re-check does not read the prefix, so it is null.
    /// </summary>
    public Task WriteAsync(System.Net.IPAddress? ip, string correlationId, Guid tokenId, Guid adminId, McpTokenRefusal refusal, CancellationToken cancellationToken) =>
        WriteAsync(ip, correlationId, tokenId, adminId, prefix: null, ReasonOf(refusal), cancellationToken);

    /// <summary>The reason code of a re-check refusal of a found token.</summary>
    public static string ReasonOf(McpTokenRefusal refusal) => refusal switch
    {
        McpTokenRefusal.Revoked => McpTokenReasons.Revoked,
        McpTokenRefusal.Expired => McpTokenReasons.Expired,
        McpTokenRefusal.StampChanged => McpTokenReasons.Stamp,
        McpTokenRefusal.AdminInactive => McpTokenReasons.Inactive,
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Only a refusal of a found token has an entry."),
    };

    private async Task WriteAsync(System.Net.IPAddress? ip, string correlationId, Guid tokenId, Guid adminId, string? prefix, string reason, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var key = (tokenId, reason);
        if (_last.TryGetValue(key, out var last) && now - last < Interval)
        {
            return;
        }

        _last[key] = now;
        if (_last.Count > 1024)
        {
            foreach (var pair in _last.Where(p => now - p.Value >= Interval))
            {
                _last.TryRemove(pair.Key, out _);
            }
        }

        var entry = new AdminAuditEntry(Action, "admin", adminId.ToString(), After: new { Id = tokenId, Prefix = prefix, Reason = reason })
        {
            Outcome = AdminAuditOutcome.Failed,
        };
        try
        {
            await unitOfWork.ExecuteAsync(
                ct => writer.WriteAsync(Actor, entry, ip, correlationId, attemptId: null, AdminAuditValues.ViaMcp, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException or InvalidOperationException or TimeoutException)
        {
            LogFailed(logger, tokenId, ex.GetType().Name);
        }
    }

    [LoggerMessage(EventId = 2403, Level = LogLevel.Warning, Message = "AdminKit could not audit a refused MCP token {TokenId} ({Error}).")]
    private static partial void LogFailed(ILogger logger, Guid tokenId, string error);
}
