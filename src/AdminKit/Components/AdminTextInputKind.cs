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

    /// <summary>
    /// A one-time code, for example from an authenticator app: plain text with a numeric keyboard on phones and the
    /// <c>one-time-code</c> autocomplete hint (an <c>autocomplete</c> attribute of the field wins).
    /// </summary>
    OneTimeCode,
}
