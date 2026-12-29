namespace AdminKit.Components;

/// <summary>The kind of input of an <see cref="AdminTextField"/>.</summary>
public enum AdminTextInputKind
{
    /// <summary>Plain text.</summary>
    Text,

    /// <summary>An email address.</summary>
    Email,

    /// <summary>A secret: the characters are hidden.</summary>
    Password,

    /// <summary>A date and a time without a zone, as the browser shows it.</summary>
    DateTimeLocal,
}
