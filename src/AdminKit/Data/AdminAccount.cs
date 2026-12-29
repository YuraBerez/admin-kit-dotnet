namespace AdminKit.Data;

/// <summary>A row of <c>admin.admins</c>: one admin account.</summary>
internal sealed class AdminAccount
{
    /// <summary>A UUID version 7.</summary>
    public Guid Id { get; set; }

    public required string Email { get; set; }

    /// <summary>The email trimmed and in upper case (invariant); unique.</summary>
    public required string NormalizedEmail { get; set; }

    public required string DisplayName { get; set; }

    /// <summary>A <c>PasswordHasher</c> V3 string.</summary>
    public required string PasswordHash { get; set; }

    public DateTimeOffset PasswordChangedAt { get; set; }

    /// <summary>32 random bytes, base64url. A new value ends every session of the admin.</summary>
    public required string SecurityStamp { get; set; }

    /// <summary>
    /// 32 random bytes, base64url, or null until the first MCP token of the admin. Every MCP token keeps the
    /// value at its issue; a new value ends every MCP token of the admin (ADR-0024). It changes with the
    /// security stamp, except at a plain sign-out (<see cref="Auth.IAdminSecurityStamp.RenewSessionsAsync"/>).
    /// </summary>
    public string? TokenStamp { get; set; }

    /// <summary>The live TOTP secret, encrypted with Data Protection.</summary>
    public byte[]? TotpSecret { get; set; }

    /// <summary>A new TOTP secret during an enrollment, encrypted; it becomes live only on confirm.</summary>
    public byte[]? TotpPendingSecret { get; set; }

    /// <summary>The last accepted TOTP time step. A code is accepted only for a greater step.</summary>
    public long? TotpLastTimeStep { get; set; }

    public bool MfaEnabled { get; set; }

    /// <summary>SHA-256 of the single-use nonce of the current pending sign-in.</summary>
    public byte[]? PendingSignInHash { get; set; }

    /// <summary>The step of the current pending sign-in: <c>mfa</c> or <c>enroll</c>.</summary>
    public string? PendingSignInStep { get; set; }

    public int AccessFailedCount { get; set; }

    public DateTimeOffset? LockoutEnd { get; set; }

    public bool IsActive { get; set; }

    public DateTimeOffset? DeactivatedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>An admin ID or a system actor such as <c>system:cli</c>.</summary>
    public required string CreatedBy { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }

    /// <summary>The concurrency token. Every write to the row adds one.</summary>
    public int Version { get; set; }
}

/// <summary>A row of <c>admin.admin_recovery_codes</c>: one hashed, single-use MFA recovery code.</summary>
internal sealed class AdminRecoveryCode
{
    public Guid Id { get; set; }

    public Guid AdminId { get; set; }

    /// <summary>SHA-256 of the normalized code.</summary>
    public required byte[] CodeHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>A row of <c>admin.admin_invitations</c>: an invite link for a new admin.</summary>
internal sealed class AdminInvitation
{
    public Guid Id { get; set; }

    public required string Email { get; set; }

    public required string NormalizedEmail { get; set; }

    /// <summary>The roles that the new admin gets.</summary>
    public required List<Guid> RoleIds { get; set; }

    /// <summary>SHA-256 of the token; unique.</summary>
    public required byte[] TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The inviter. Null after the inviter was deleted.</summary>
    public Guid? CreatedBy { get; set; }

    public DateTimeOffset? AcceptedAt { get; set; }

    public Guid? AcceptedAdminId { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public string? RevokedBy { get; set; }
}

/// <summary>A row of <c>admin.admin_tokens</c>: a single-use setup or password reset token.</summary>
internal sealed class AdminToken
{
    public const string SetupPurpose = "setup";
    public const string PasswordResetPurpose = "password_reset";

    public Guid Id { get; set; }

    /// <summary><see cref="SetupPurpose"/> or <see cref="PasswordResetPurpose"/>.</summary>
    public required string Purpose { get; set; }

    /// <summary>Null for a setup token; the target admin for a password reset token.</summary>
    public Guid? AdminId { get; set; }

    /// <summary>SHA-256 of the token; unique.</summary>
    public required byte[] TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public required string CreatedBy { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>A row of <c>admin.data_protection_keys</c>: one key of the opt-in key store.</summary>
internal sealed class DataProtectionKey
{
    public int Id { get; set; }

    public string? FriendlyName { get; set; }

    public required string Xml { get; set; }
}
