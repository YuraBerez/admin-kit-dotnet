namespace AdminKit;

/// <summary>A profile change for <see cref="IAdminUserProfileStore.UpdateProfileAsync"/>.</summary>
public sealed class AdminUserProfileChange
{
    /// <summary>The user ID.</summary>
    public required string UserId { get; init; }

    /// <summary>Only the changed editable fields, by key, with values that passed the field checks.</summary>
    public required IReadOnlyDictionary<string, object?> Changes { get; init; }

    /// <summary><see cref="AdminUserDetails.Version"/> of the details that the form showed, or null.</summary>
    public string? Version { get; init; }

    /// <summary>The reason of the admin, or null.</summary>
    public string? Reason { get; init; }
}

/// <summary>An email change for <see cref="IAdminUserEmailStore.RequestEmailChangeAsync"/>.</summary>
public sealed class AdminUserEmailChange
{
    /// <summary>The user ID.</summary>
    public required string UserId { get; init; }

    /// <summary>The new email: trimmed, syntax checked, at most 254 characters.</summary>
    public required string NewEmail { get; init; }

    /// <summary>The reason of the admin.</summary>
    public required string Reason { get; init; }
}

/// <summary>A password reset for <see cref="IAdminUserPasswordStore.SendPasswordResetAsync"/>.</summary>
public sealed class AdminUserPasswordReset
{
    /// <summary>The user ID.</summary>
    public required string UserId { get; init; }

    /// <summary>The reason of the admin.</summary>
    public required string Reason { get; init; }
}

/// <summary>A block or unblock for <see cref="IAdminUserBlockStore.SetBlockedAsync"/>.</summary>
public sealed class AdminUserBlockChange
{
    /// <summary>The user ID.</summary>
    public required string UserId { get; init; }

    /// <summary>True to block, false to unblock.</summary>
    public required bool Blocked { get; init; }

    /// <summary>The reason of the admin.</summary>
    public required string Reason { get; init; }
}
