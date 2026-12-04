namespace AdminKit;

/// <summary>The kind of a user field. It sets the value type, the display and the edit control.</summary>
public enum AdminUserFieldKind
{
    /// <summary>One line of text (<see cref="string"/>).</summary>
    Text = 0,

    /// <summary>Text with line breaks (<see cref="string"/>).</summary>
    MultilineText = 1,

    /// <summary>A phone number (<see cref="string"/>).</summary>
    Phone = 2,

    /// <summary>
    /// A URL (<see cref="string"/>). It shows as a link only when it is an absolute URI with the
    /// scheme <c>http</c>, <c>https</c> or <c>mailto</c>; any other value shows as text.
    /// </summary>
    Url = 3,

    /// <summary>Yes or no (<see cref="bool"/>).</summary>
    Boolean = 4,

    /// <summary>A whole number (<see cref="long"/>).</summary>
    WholeNumber = 5,

    /// <summary>A decimal number (<see cref="decimal"/>).</summary>
    DecimalNumber = 6,

    /// <summary>A date (<see cref="DateOnly"/>).</summary>
    Date = 7,

    /// <summary>A point in time (<see cref="DateTimeOffset"/>).</summary>
    DateTime = 8,

    /// <summary>One of <see cref="AdminUserField.Choices"/> (<see cref="string"/>, the choice value).</summary>
    Choice = 9,
}
