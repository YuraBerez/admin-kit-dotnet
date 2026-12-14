namespace AdminKit.Components;

/// <summary>How an <see cref="AdminPager"/> pages.</summary>
public enum AdminPagerMode
{
    /// <summary>By page number with a known total: "1-25 of 120".</summary>
    Offset,

    /// <summary>By cursor without a total: "25 rows".</summary>
    Cursor,
}
