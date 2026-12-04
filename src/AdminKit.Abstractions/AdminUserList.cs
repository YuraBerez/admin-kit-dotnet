namespace AdminKit;

/// <summary>One page of users from <see cref="IAdminUserStore.SearchAsync"/>.</summary>
public sealed class AdminUserList
{
    /// <summary>The users of the page, at most <see cref="AdminUserQuery.PageSize"/>.</summary>
    public required IReadOnlyList<AdminUserSummary> Items { get; init; }

    /// <summary>The count of all matching users, or null when the store cannot count cheaply. With null the list pages by <see cref="HasMore"/>.</summary>
    public long? TotalCount { get; init; }

    /// <summary>True when a page after this one has users. Used when <see cref="TotalCount"/> is null.</summary>
    public bool HasMore { get; init; }
}
