namespace AdminKit;

/// <summary>A user from <see cref="IAdminUserStore.FindAsync"/>.</summary>
public sealed class AdminUserDetails
{
    /// <summary>The user ID.</summary>
    public required string Id { get; init; }

    /// <summary>The name to show; not empty.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The email, or null.</summary>
    public string? Email { get; init; }

    /// <summary>True when the user confirmed the email; null when the store does not know.</summary>
    public bool? EmailConfirmed { get; init; }

    /// <summary>The new email of a change that waits for the confirmation of the user, or null.</summary>
    public string? PendingEmail { get; init; }

    /// <summary>True when the user cannot sign in.</summary>
    public bool IsBlocked { get; init; }

    /// <summary>When the user was created, or null.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>The last sign-in, or null.</summary>
    public DateTimeOffset? LastSignInAt { get; init; }

    /// <summary>The values of the declared fields, by field key. A missing key shows as empty.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; init; } = new Dictionary<string, object?>();

    /// <summary>
    /// An optional concurrency token (for example a row version). AdminKit returns it in
    /// <see cref="AdminUserProfileChange.Version"/>; the store can refuse a stale change with
    /// <see cref="AdminUserResult.Conflict"/>.
    /// </summary>
    public string? Version { get; init; }
}
