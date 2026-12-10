namespace AdminKit.FeatureFlags;

/// <summary>The value type of a key. PR 1 has bool only; string, integer, number and JSON follow (plan 3.2).</summary>
internal enum FlagValueType
{
    Bool,
}

/// <summary>A key that the host declared in code.</summary>
/// <param name="Key">The canonical key.</param>
/// <param name="Type">The value type.</param>
/// <param name="Description">The text for the admin page.</param>
/// <param name="Group">The group on the admin page.</param>
/// <param name="Default">The code default as canonical text, or null.</param>
internal sealed record FlagDeclaration(string Key, FlagValueType Type, string? Description, string? Group, string? Default);

/// <summary>A problem that a rule reported.</summary>
internal sealed record FlagIssue(string Key, string Message, bool IsError);

/// <summary>Parse and format of values (plan 3.2).</summary>
internal static class FlagValues
{
    /// <summary>The stored name of a type (column <c>value_type</c>).</summary>
    public static string StoredName(FlagValueType type) => type switch
    {
        FlagValueType.Bool => "bool",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static string Format(bool value) => value ? "true" : "false";

    /// <summary>Parses an admin input to the canonical text, or gives the error text.</summary>
    public static bool TryParse(FlagDeclaration declaration, string? text, out string canonical, out string? error)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        canonical = string.Empty;
        error = null;
        switch (declaration.Type)
        {
            case FlagValueType.Bool when bool.TryParse(text?.Trim(), out var value):
                canonical = Format(value);
                return true;
            case FlagValueType.Bool:
                error = "The value must be true or false.";
                return false;
            default:
                error = "The value type is not supported.";
                return false;
        }
    }

    /// <summary>
    /// True when a stored text is valid for the declaration as it is now: the canonical form, and every
    /// declared check passes (plan 4.3). A row that fails is ignored, never put into the configuration.
    /// </summary>
    public static bool IsValidStored(FlagDeclaration declaration, string valueType, string value) =>
        string.Equals(valueType, StoredName(declaration.Type), StringComparison.Ordinal)
        && TryParse(declaration, value, out var canonical, out _)
        && string.Equals(canonical, value, StringComparison.Ordinal);

    /// <summary>True when a configuration value can be read as the type of the declaration.</summary>
    public static bool IsValidConfigurationValue(FlagDeclaration declaration, string value) =>
        TryParse(declaration, value, out _, out _);
}
