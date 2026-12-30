using System.Globalization;
using System.Security.Claims;
using System.Text;

namespace AdminKit.Mcp.Tokens;

/// <summary>The lifetimes that an admin can give a token at issue, in days.</summary>
internal enum McpTokenLifetime
{
    OneDay = 1,
    SevenDays = 7,
    ThirtyDays = 30,
}

/// <summary>The fresh proof that a token issue needs, from the admin row (not from the session).</summary>
internal enum McpProofKind
{
    /// <summary>The admin has no MFA enrolled: the current password.</summary>
    Password,

    /// <summary>The admin has MFA enrolled: a current TOTP code (the password alone is not accepted).</summary>
    Totp,
}

/// <summary>
/// A request for a new token. It never carries the proof: the proof is a separate argument of
/// <see cref="IMcpTokenService.IssueAsync"/>, so the text form of the request (<c>ToString</c>, a log of the object) cannot show it.
/// </summary>
/// <param name="Name">The label: 1 to 100 characters after trim, no control characters.</param>
/// <param name="Lifetime">The lifetime; at most <c>MaxTokenLifetime</c>.</param>
/// <param name="ReadOnly">True (the default): the token cannot write or reveal.</param>
internal sealed record McpTokenRequest(string Name, McpTokenLifetime Lifetime, bool ReadOnly = true);

/// <summary>
/// A new token. <see cref="Token"/> shows once; it is never stored or logged. The text form of the
/// record (<c>ToString</c>, string interpolation, a structured log of the object) masks it.
/// </summary>
internal sealed record McpTokenIssued(Guid Id, string Token, string Prefix, DateTimeOffset ExpiresAt, DateTimeOffset? MfaUntil, bool ReadOnly)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(CultureInfo.InvariantCulture, $"Id = {Id}, Token = ***, Prefix = {Prefix}, ExpiresAt = {ExpiresAt:O}, MfaUntil = {MfaUntil:O}, ReadOnly = {ReadOnly}");
        return true;
    }
}

/// <summary>A usable token in a list. It never carries the token text or its hash.</summary>
internal sealed record McpTokenSummary(
    Guid Id,
    string Name,
    string Prefix,
    bool ReadOnly,
    DateTimeOffset? MfaUntil,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt,
    string? LastUsedIp);

/// <summary>Issue, list and revoke tokens (the token UI calls it). Every call needs a cookie principal: a token principal is refused.</summary>
internal interface IMcpTokenService
{
    /// <summary>The lifetimes at most <c>MaxTokenLifetime</c>, the shortest first.</summary>
    IReadOnlyList<McpTokenLifetime> Lifetimes { get; }

    /// <summary>
    /// Until when a token issued now with <paramref name="lifetime"/> is MFA-grade: null when the session of the
    /// caller has no MFA step (or no sign-in time), else the earliest of the end of that session (its sign-in time
    /// plus the absolute session limit), the absolute session limit from now, and the expiry of the token.
    /// </summary>
    DateTimeOffset? MfaUntilFor(McpTokenLifetime lifetime);

    /// <summary>The proof that <see cref="IssueAsync"/> needs from the caller now (<c>admins.mfa_enabled</c> of the row).</summary>
    /// <exception cref="AdminForbiddenException">A token principal, or no admin.</exception>
    Task<McpProofKind> ProofKindAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Issues a token for the caller. Needs <c>adminkit_mcp.use</c> and a fresh <paramref name="proof"/>: a current
    /// TOTP code for an admin with MFA enrolled, else the password. The proof is checked outside the unit of work, with
    /// the attempt counter and the lockout of the sign-in; it is never stored, logged or audited. A read-write token
    /// also needs an MFA session. The checks that count no attempt run first: the permission, the read-write rule and
    /// the session state.
    /// </summary>
    /// <exception cref="McpTokenException">
    /// <c>name_invalid</c>, <c>lifetime_not_allowed</c>, <c>mfa_required</c>, <c>session_ended</c>, <c>proof_required</c>,
    /// <c>proof_failed</c>, <c>proof_replay</c>, <c>proof_unavailable</c>, <c>locked_out</c> or <c>too_many_tokens</c>.
    /// </exception>
    /// <exception cref="AdminForbiddenException">A token principal, or no <c>adminkit_mcp.use</c>.</exception>
    Task<McpTokenIssued> IssueAsync(McpTokenRequest request, string? proof, CancellationToken cancellationToken);

    /// <summary>
    /// The usable tokens (not revoked, not expired, not idle, on the current token stamp) of
    /// <paramref name="adminId"/> (null: the caller), the newest first. The own tokens need
    /// <c>adminkit_mcp.use</c>; the tokens of another admin need <c>adminkit_mcp.tokens.manage</c>.
    /// </summary>
    Task<IReadOnlyList<McpTokenSummary>> ListAsync(Guid? adminId, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes a token. An own token needs no permission; the token of another admin needs
    /// <c>adminkit_mcp.tokens.manage</c> and rule A3. A second revoke changes nothing.
    /// </summary>
    /// <exception cref="McpTokenException"><c>not_found</c>.</exception>
    Task RevokeAsync(Guid tokenId, CancellationToken cancellationToken);
}

/// <summary>What a database re-check is for.</summary>
internal enum McpTokenUse
{
    Write,
    Reveal,
}

/// <summary>Why the database re-check refused a token principal.</summary>
internal enum McpTokenRefusal
{
    NotToken,
    Revoked,
    Expired,
    StampChanged,
    AdminInactive,
    ReadOnly,
}

/// <summary>The database re-check before a write or a reveal (the pipeline and the write and reveal tools call it).</summary>
internal interface IMcpTokenCheck
{
    /// <summary>Reads the token row and the admin with no cache. Null when the token may do <paramref name="use"/>.</summary>
    Task<McpTokenRefusal?> CheckAsync(ClaimsPrincipal user, McpTokenUse use, CancellationToken cancellationToken);
}

/// <summary>The MCP claims of a token principal, next to the core claims <c>adminkit:tid</c> and <c>adminkit:via</c>.</summary>
internal static class AdminMcpClaims
{
    /// <summary>Present (value <c>true</c>) only for a read-only token.</summary>
    public const string ReadOnly = "adminkit:ro";
}

/// <summary>A token request that the rules refuse. <see cref="Code"/> is one of the constants.</summary>
internal sealed class McpTokenException : Exception
{
    public const string NameInvalid = "name_invalid";
    public const string LifetimeNotAllowed = "lifetime_not_allowed";
    public const string TooManyTokens = "too_many_tokens";
    public const string NotFound = "not_found";
    public const string SessionEnded = "session_ended";

    /// <summary>No proof was given (no attempt is counted).</summary>
    public const string ProofRequired = "proof_required";

    /// <summary>A wrong code or password, or the password of an admin with MFA enrolled.</summary>
    public const string ProofFailed = "proof_failed";

    /// <summary>A TOTP code of a time step that was already used (a sign-in, a step-up or an earlier token).</summary>
    public const string ProofReplay = "proof_replay";

    /// <summary>The TOTP secret cannot be decrypted: the admin signs in with a recovery code and enrolls again.</summary>
    public const string ProofUnavailable = "proof_unavailable";

    /// <summary>The account is locked by the sign-in lockout (the counter is shared).</summary>
    public const string LockedOut = "locked_out";

    /// <summary>A read-write token from a session without MFA (no attempt is counted).</summary>
    public const string MfaRequired = "mfa_required";

    public McpTokenException()
        : this(NotFound)
    {
    }

    public McpTokenException(string code)
        : base($"The MCP token request is refused: {code}.")
    {
        Code = code;
    }

    public McpTokenException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = NotFound;
    }

    public string Code { get; }
}
