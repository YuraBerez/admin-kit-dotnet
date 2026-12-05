namespace AdminKit;

/// <summary>How the list of an entity filters a column.</summary>
public enum AdminFilterKind
{
    /// <summary>The default of the column kind: contains for text, a date range for a date or time, an exact value for the other kinds.</summary>
    Default = 0,

    /// <summary>The column has exactly the value.</summary>
    Exact = 1,

    /// <summary>The text column contains the value (case-insensitive). Text columns only.</summary>
    Contains = 2,

    /// <summary>The value is between a lower and an upper limit; each limit is optional and inclusive. Number, date and time columns only.</summary>
    Range = 3,
}
