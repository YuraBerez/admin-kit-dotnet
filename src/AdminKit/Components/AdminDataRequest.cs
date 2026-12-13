namespace AdminKit.Components;

/// <summary>
/// What an <see cref="AdminDataTable{TItem}"/> asks its host for: one page. The members are init-only,
/// so a later member is not a breaking change. A table in offset mode sets <see cref="Page"/> and no
/// <see cref="Cursor"/>; a table in cursor mode sets <see cref="Cursor"/> (null for the first page).
/// </summary>
public sealed record AdminDataRequest
{
    /// <summary>The page number, from 1. A host in cursor mode ignores it.</summary>
    public int Page { get; init; } = 1;

    /// <summary>The number of rows, from 1 to <see cref="AdminDataTable{TItem}.MaxPageSize"/>.</summary>
    public int PageSize { get; init; } = 25;

    /// <summary>The <see cref="AdminColumn{TItem}.Key"/> of the sorted column, or null for the host's default order.</summary>
    public string? SortKey { get; init; }

    /// <summary>True to sort from the highest to the lowest.</summary>
    public bool Descending { get; init; }

    /// <summary>The text of the search box, or null. It has at most 200 characters.</summary>
    public string? Search { get; init; }

    /// <summary>The opaque cursor that the host gave in <see cref="AdminDataPage{TItem}.NextCursor"/>, or null for the first page.</summary>
    public string? Cursor { get; init; }
}
