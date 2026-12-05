namespace AdminKit;

/// <summary>A user in the list.</summary>
public sealed class AdminUserSummary
{
    /// <summary>The user ID, 1 to 200 characters.</summary>
    public required string Id { get; init; }

    /// <summary>The name to show; not empty.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The email, or null.</summary>
    public string? Email { get; init; }

    /// <summary>True when the user cannot sign in.</summary>
    public bool IsBlocked { get; init; }

    /// <summary>When the user was created, or null.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>The values of the fields with <see cref="AdminUserField.ShowInList"/>, by field key.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; init; } = new Dictionary<string, object?>();
}
