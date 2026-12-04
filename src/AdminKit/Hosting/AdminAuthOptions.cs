namespace AdminKit;

/// <summary>Who must use MFA (TOTP).</summary>
public enum AdminMfaPolicy
{
    /// <summary>Every admin enrolls TOTP and uses it at every sign-in. The default.</summary>
    Required = 0,

    /// <summary>
    /// MFA is optional at sign-in; a sensitive permission still needs a session with MFA (a step-up
    /// with a TOTP code).
    /// </summary>
    SensitivePermissionsOnly = 1,
}

/// <summary>Session lifetimes of the admin cookie.</summary>
public sealed class AdminSessionOptions
{
    /// <summary>The sliding idle limit. Default 30 minutes; 5 minutes to 12 hours.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>The limit from sign-in, also with activity. Default 8 hours; at least <see cref="IdleTimeout"/>, at most 7 days.</summary>
    public TimeSpan AbsoluteTimeout { get; set; } = TimeSpan.FromHours(8);

    /// <summary>
    /// How often a session checks the security stamp and the active state of its admin. Default
    /// 1 minute; 0 (every request) to 30 minutes.
    /// </summary>
    public TimeSpan SecurityStampValidationInterval { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>Lockout and the sign-in rate limit.</summary>
public sealed class AdminSignInOptions
{
    /// <summary>
    /// Failed password, TOTP and recovery code attempts (one counter) before the account locks.
    /// Default 5; 3 to 20.
    /// </summary>
    public int MaxFailedAttempts { get; set; } = 5;

    /// <summary>How long a lockout lasts. Default 15 minutes; 1 minute to 24 hours.</summary>
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Sign-in form posts per minute per client IP address. Default 10; 3 to 100.</summary>
    public int RateLimitPerMinute { get; set; } = 10;
}

/// <summary>The password rules.</summary>
public sealed class AdminPasswordOptions
{
    /// <summary>
    /// The minimum length in characters. Default 12; 8 to 64. The maximum is 128. There are no
    /// composition rules; common passwords, the email and the display name are refused.
    /// </summary>
    public int MinLength { get; set; } = 12;
}

/// <summary>Lifetimes of invitation and password reset links.</summary>
public sealed class AdminInvitationOptions
{
    /// <summary>How long an invitation link is valid. Default 72 hours; 1 hour to 14 days.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(72);

    /// <summary>How long a password reset link is valid. Default 24 hours; 15 minutes to 7 days.</summary>
    public TimeSpan PasswordResetLifetime { get; set; } = TimeSpan.FromHours(24);
}
