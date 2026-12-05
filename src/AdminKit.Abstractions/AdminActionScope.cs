namespace AdminKit;

/// <summary>
/// Where an action shows and runs. The action runner checks the scope again at run time: a
/// row-only action is refused in a bulk run, and a bulk-only action in a single run.
/// </summary>
[Flags]
public enum AdminActionScope
{
    /// <summary>On one target: a row of a list or a detail page.</summary>
    Row = 1,

    /// <summary>On a selection of targets (at most 100 in one run).</summary>
    Bulk = 2,

    /// <summary>On one target and on a selection.</summary>
    RowAndBulk = Row | Bulk,
}
