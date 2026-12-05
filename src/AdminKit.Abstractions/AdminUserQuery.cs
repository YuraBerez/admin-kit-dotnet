namespace AdminKit;

/// <summary>A query for one page of users. AdminKit builds it from the list page and checks it before the store call.</summary>
public sealed class AdminUserQuery
{
    /// <summary>The longest search text.</summary>
    public const int MaxSearchLength = 200;

    /// <summary>The largest page size.</summary>
    public const int MaxPageSize = 100;

    /// <summary>Free text from the search box: trimmed, 1 to 200 characters, or null. The store decides what it matches (for example the name, the email or the ID).</summary>
    public string? Search { get; init; }

    /// <summary>
    /// Filter values by field key, only for fields with <see cref="AdminUserField.Filterable"/>. The
    /// value type follows the field kind: <see cref="AdminUserFieldKind.Text"/> and
    /// <see cref="AdminUserFieldKind.Choice"/> give a <see cref="string"/>,
    /// <see cref="AdminUserFieldKind.Boolean"/> gives a <see cref="bool"/>.
    /// </summary>
    public IReadOnlyDictionary<string, object> Filters { get; init; } = new Dictionary<string, object>();

    /// <summary>The blocked filter: null = all users, true = blocked users only, false = users that are not blocked.</summary>
    public bool? Blocked { get; init; }

    /// <summary>
    /// The sort key: the key of a field with <see cref="AdminUserField.Sortable"/>, or a built-in
    /// key (<c>display_name</c>, <c>email</c>, <c>created_at</c>); null for the default order of the store.
    /// </summary>
    public string? SortBy { get; init; }

    /// <summary>True to sort in descending order.</summary>
    public bool SortDescending { get; init; }

    /// <summary>The zero-based page index.</summary>
    public int PageIndex { get; init; }

    /// <summary>The page size, 1 to 100. The default is 25.</summary>
    public int PageSize { get; init; } = 25;
}
