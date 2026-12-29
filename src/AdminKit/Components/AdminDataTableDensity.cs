namespace AdminKit.Components;

/// <summary>The row density of an <see cref="AdminDataTable{TItem}"/>.</summary>
public enum AdminDataTableDensity
{
    /// <summary>The default row height.</summary>
    Comfortable = 0,

    /// <summary>Denser rows, for a long list.</summary>
    Compact = 1,
}
