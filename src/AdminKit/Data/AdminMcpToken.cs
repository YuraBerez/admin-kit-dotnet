namespace AdminKit.Data;

/// <summary>
/// A row of <c>admin.mcp_tokens</c>: one bearer token of an admin for the MCP endpoint of the
/// optional package AdminKit.Mcp. The row keeps the SHA-256 hash of the token, never the token. The
/// table ships in every provider package, also for a host without that package; no code of
/// <c>AdminKit</c> reads or writes it.
/// </summary>
internal sealed class AdminMcpToken
{
    public const int NameMaxLength = 100;

    public const int PrefixLength = 12;

    public const int IpMaxLength = 45;

    /// <summary>A UUID version 7.</summary>
    public Guid Id { get; set; }

    public Guid AdminId { get; set; }

    /// <summary>The label that the admin gave the token.</summary>
    public required string Name { get; set; }

    /// <summary>SHA-256 of the token; unique.</summary>
    public required byte[] TokenHash { get; set; }

    /// <summary>The first characters of the token, for display only.</summary>
    public required string Prefix { get; set; }

    /// <summary>
    /// The token stamp of the admin (<see cref="AdminAccount.TokenStamp"/>) at issue. The column keeps its
    /// first name, <c>security_stamp</c>.
    /// </summary>
    public required string TokenStamp { get; set; }

    public bool ReadOnly { get; set; }

    /// <summary>The end of the MFA-grade window; null when the token is never MFA-grade.</summary>
    public DateTimeOffset? MfaUntil { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The last use, kept to the minute; null when the token was never used.</summary>
    public DateTimeOffset? LastUsedAt { get; set; }

    /// <summary>The address of the last use with its host part cleared.</summary>
    public string? LastUsedIp { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>The admin ID or the system actor that revoked the token.</summary>
    public string? RevokedBy { get; set; }
}
