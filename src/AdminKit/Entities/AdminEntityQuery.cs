namespace AdminKit.Entities;

/// <summary>A filter of the list: a typed value for an exact or contains filter, or the limits of a range (each optional).</summary>
internal sealed record AdminEntityFilterValue(object? Value, object? Min = null, object? Max = null);

/// <summary>One page of the list of an entity, as the list page asks for it.</summary>
internal sealed class AdminEntityQuery
{
    public const int MaxPageSize = 100;

    public const int MaxSearchLength = 200;

    /// <summary>The search text (trimmed, 1 to 200 characters), or null.</summary>
    public string? Search { get; init; }

    /// <summary>The filters by column key; the values have the type of the column (without nullable).</summary>
    public IReadOnlyDictionary<string, AdminEntityFilterValue> Filters { get; init; } = new Dictionary<string, AdminEntityFilterValue>(StringComparer.Ordinal);

    /// <summary>The key of a sortable column, or null for the default sort.</summary>
    public string? SortBy { get; init; }

    public bool SortDescending { get; init; }

    /// <summary>The page, from 0.</summary>
    public int PageIndex { get; init; }

    public int PageSize { get; init; } = 25;

    /// <summary>True for the deleted rows only (an entity with <see cref="AdminEntity.CanRestore"/>); false for the rows that are not deleted.</summary>
    public bool Deleted { get; init; }

    /// <summary>
    /// True: without <see cref="SortBy"/>, the rows are in key order and the default sort column is not used (the MCP
    /// read tools set it when the default sort column is masked, so the order does not show the hidden values). The
    /// service refuses it together with <see cref="SortBy"/>.
    /// </summary>
    public bool KeyOrder { get; init; }

    /// <summary>Set by the service: the references whose target entity the admin may not read (the list shows the key without the display text).</summary>
    public IReadOnlySet<AdminEntityReference> HiddenReferences { get; init; } = new HashSet<AdminEntityReference>();
}

/// <summary>One row of the list: the key as invariant text and the values of the columns in column order (<see cref="AdminEntityValues.Masked"/> for a sensitive member).</summary>
internal sealed record AdminEntityRow(string Id, IReadOnlyList<object?> Values);

/// <summary>One page of rows. <see cref="TotalCount"/> is null with <see cref="AdminEntityCount.None"/>.</summary>
internal sealed record AdminEntityPage(IReadOnlyList<AdminEntityRow> Rows, long? TotalCount, bool HasMore);

/// <summary>The rows of one child table of the detail page; <see cref="More"/> when the collection has more than the limit.</summary>
internal sealed record AdminEntityChildRows(AdminEntityChildSet Set, IReadOnlyList<IReadOnlyList<object?>> Rows, bool More);

/// <summary>
/// One row of the detail page: the key, the title, the values of the detail members, the child
/// tables, and the values of the concurrency tokens of the EF model (null without a token), which
/// the edit form sends back with its changes.
/// </summary>
internal sealed record AdminEntityRecord(string Id, string? Title, IReadOnlyList<object?> Values, IReadOnlyList<AdminEntityChildRows> Children, IReadOnlyList<object?>? Version = null);

/// <summary>A database call of an entity failed or did not answer in time. The message has no value and no search text.</summary>
internal sealed class AdminEntityException(string entity, string operation, bool timedOut, Exception? innerException = null)
    : Exception($"The entity '{entity}' {(timedOut ? "did not answer in time" : "failed")} in {operation}.", innerException)
{
    public string Entity { get; } = entity;

    public string Operation { get; } = operation;

    public bool TimedOut { get; } = timedOut;
}
