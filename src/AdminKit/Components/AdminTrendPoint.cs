namespace AdminKit.Components;

/// <summary>One point of an <see cref="AdminTrendChart"/>: a value on a date.</summary>
/// <param name="date">The date of the point.</param>
/// <param name="value">The value.</param>
public sealed class AdminTrendPoint(DateOnly date, decimal value)
{
    /// <summary>The date of the point.</summary>
    public DateOnly Date { get; } = date;

    /// <summary>The value.</summary>
    public decimal Value { get; } = value;
}
