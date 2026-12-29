namespace AdminKit;

/// <summary>The result row of the range counts query: one counter for each range slot (a conditional aggregate of one pass).</summary>
internal sealed class RangeCounts
{
    public long C0 { get; set; }

    public long C1 { get; set; }

    public long C2 { get; set; }

    public long C3 { get; set; }

    public long C4 { get; set; }

    public long C5 { get; set; }

    public long C6 { get; set; }

    public long C7 { get; set; }

    public long C8 { get; set; }

    public long C9 { get; set; }

    public long C10 { get; set; }

    public long C11 { get; set; }

    public long C12 { get; set; }

    public long C13 { get; set; }

    public long C14 { get; set; }

    public long C15 { get; set; }

    /// <summary>The name of the property of slot <paramref name="index"/>.</summary>
    public static string Slot(int index) => "C" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public long Get(int index) =>
        index switch
        {
            0 => C0,
            1 => C1,
            2 => C2,
            3 => C3,
            4 => C4,
            5 => C5,
            6 => C6,
            7 => C7,
            8 => C8,
            9 => C9,
            10 => C10,
            11 => C11,
            12 => C12,
            13 => C13,
            14 => C14,
            15 => C15,
            _ => throw new ArgumentOutOfRangeException(nameof(index)),
        };
}
