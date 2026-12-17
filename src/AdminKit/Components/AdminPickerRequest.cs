namespace AdminKit.Components;

/// <summary>
/// What an <see cref="AdminEntityPicker"/> asks of its host: one page of choices. The host never has to
/// return all rows.
/// </summary>
public sealed class AdminPickerRequest
{
    /// <summary>The most characters of <see cref="Text"/>.</summary>
    public const int MaxTextLength = 200;

    /// <summary>The most rows of one page.</summary>
    public const int MaxTake = 25;

    /// <summary>The text that the admin typed, trimmed and at most <see cref="MaxTextLength"/> characters; null for no text.</summary>
    public string? Text { get; init; }

    /// <summary>The number of choices to skip, 0 or more.</summary>
    public int Skip { get; init; }

    /// <summary>The number of choices to return, 1 to <see cref="MaxTake"/>.</summary>
    public int Take { get; init; } = 10;
}
