namespace AdminKit.Components;

/// <summary>The answer of a host to an <see cref="AdminPickerRequest"/>: one page of choices.</summary>
public sealed class AdminPickerPage
{
    /// <summary>Creates a page.</summary>
    /// <param name="items">The choices of the page, at most <see cref="AdminPickerRequest.Take"/>.</param>
    /// <param name="hasMore">True when more choices follow after this page.</param>
    public AdminPickerPage(IReadOnlyList<AdminPickerItem> items, bool hasMore)
    {
        ArgumentNullException.ThrowIfNull(items);
        Items = items;
        HasMore = hasMore;
    }

    /// <summary>The choices of the page.</summary>
    public IReadOnlyList<AdminPickerItem> Items { get; }

    /// <summary>True when more choices follow. The picker then shows "Show more".</summary>
    public bool HasMore { get; }
}
