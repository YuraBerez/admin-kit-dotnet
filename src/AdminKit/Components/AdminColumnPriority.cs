namespace AdminKit.Components;

/// <summary>How important a column is when the table is narrow.</summary>
public enum AdminColumnPriority
{
    /// <summary>The column shows at every width.</summary>
    High,

    /// <summary>The column shows at every width. This is the default.</summary>
    Normal,

    /// <summary>The column hides under 600 pixels and shows again in card mode.</summary>
    Low,
}
