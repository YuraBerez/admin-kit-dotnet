namespace AdminKit.Components;

/// <summary>
/// The answer of a host to an <see cref="AdminDataRequest"/>. A host with a total count (offset paging)
/// sets <see cref="TotalCount"/>. A host without one (keyset paging, for example the audit log) leaves
/// it null and sets <see cref="NextCursor"/>: the table then pages with the cursors. The cursor is
/// opaque; the table never reads it.
/// </summary>
/// <typeparam name="TItem">The row type.</typeparam>
public sealed record AdminDataPage<TItem>
{
    /// <summary>The rows of the page.</summary>
    public IReadOnlyList<TItem> Items { get; init; } = [];

    /// <summary>The number of rows in all pages, or null when it is not known (cursor mode).</summary>
    public long? TotalCount { get; init; }

    /// <summary>True when a next page exists. Only used in cursor mode.</summary>
    public bool HasNext { get; init; }

    /// <summary>The cursor of the next page. A host that pages forward only fills just this one.</summary>
    public string? NextCursor { get; init; }

    /// <summary>
    /// The cursor of the previous page, optional. A host that can page backward cheaply sets it, and it wins
    /// over the cursor stack that the table keeps.
    /// </summary>
    public string? PreviousCursor { get; init; }
}
