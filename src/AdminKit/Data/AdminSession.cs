namespace AdminKit.Data;

/// <summary>
/// A row of <c>admin.admin_sessions</c>: one sign-in of an admin, for the sessions list and the
/// forced sign-out. The cookie carries <see cref="Id"/>; a revoked or expired row ends the session
/// at the next request. The row keeps only a device summary and a shortened IP address.
/// </summary>
internal sealed class AdminSession
{
    public const int DeviceMaxLength = 100;

    public const int IpMaxLength = 45;

    /// <summary>A UUID version 7; the <c>adminkit:sid</c> claim of the cookie.</summary>
    public Guid Id { get; set; }

    public Guid AdminId { get; set; }

    /// <summary>
    /// The security stamp that the session carries. A session whose stamp is not the stored stamp of
    /// the admin is ended already (password change, sign out everywhere) and is not listed.
    /// </summary>
    public required string SecurityStamp { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The last request that the session was seen at, kept to the minute.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>The sign-in time plus the absolute session limit.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>A short text such as "Firefox on Windows". The raw user agent is not stored.</summary>
    public required string Device { get; set; }

    /// <summary>The address of the sign-in with its last part cleared (IPv4: last byte; IPv6: last 80 bits).</summary>
    public string? IpSummary { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>The admin ID of the admin who ended the session.</summary>
    public string? RevokedBy { get; set; }
}
