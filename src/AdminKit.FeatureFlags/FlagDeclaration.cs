using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdminKit.FeatureFlags;

/// <summary>The value type of a key (plan 3.2).</summary>
internal enum FlagValueType
{
    Bool,
    String,
    Integer,
    Number,
    Json,
}

/// <summary>
/// The limits of a value: <c>Min</c> and <c>Max</c> (integer and number), <c>MaxLength</c> (string) and
/// <c>MaxBytes</c> (JSON). A declared key and a dynamic key use the same type, so the same checks apply
/// (plan 3.4: "the limits are the same as 3.2, with the same hard caps").
/// </summary>
/// <param name="Min">The smallest value, or null.</param>
/// <param name="Max">The largest value, or null.</param>
/// <param name="MaxLength">The most characters of a string, or null for 1,000.</param>
/// <param name="MaxBytes">The most bytes of a JSON text, or null for the hard cap.</param>
internal sealed record FlagLimits(decimal? Min = null, decimal? Max = null, int? MaxLength = null, int? MaxBytes = null)
{
    /// <summary>The most bytes of any value as UTF-8 (plan 3.1).</summary>
    public const int HardMaxBytes = 16 * 1024;

    /// <summary>The default <c>MaxLength</c> of a string.</summary>
    public const int DefaultMaxLength = 1000;

    /// <summary>The most levels of a JSON value.</summary>
    public const int MaxJsonDepth = 32;

    /// <summary>No limit set.</summary>
    public static FlagLimits None { get; } = new();

    public int EffectiveMaxLength => MaxLength ?? DefaultMaxLength;

    public int EffectiveMaxBytes => MaxBytes ?? HardMaxBytes;

    /// <summary>The problems of the limits for a type, as texts for the start check or the dialog. Empty when they are valid.</summary>
    public IReadOnlyList<string> Problems(FlagValueType type)
    {
        var problems = new List<string>();
        if (type == FlagValueType.String && MaxLength is { } length && (length < 1 || length > HardMaxBytes))
        {
            problems.Add($"The maximum length must be 1 to {HardMaxBytes}.");
        }

        if (type == FlagValueType.Json && MaxBytes is { } bytes && (bytes < 1 || bytes > HardMaxBytes))
        {
            problems.Add($"The maximum size must be 1 to {HardMaxBytes} bytes.");
        }

        if (type is FlagValueType.Integer or FlagValueType.Number && Min is { } min && Max is { } max && min > max)
        {
            problems.Add("The minimum must not be more than the maximum.");
        }

        return problems;
    }
}

/// <summary>A key that the host declared in code, or the schema of a dynamic key as a declaration.</summary>
/// <param name="Key">The canonical key.</param>
/// <param name="Type">The value type.</param>
/// <param name="Description">The text for the admin page.</param>
/// <param name="Group">The group on the admin page.</param>
/// <param name="Default">The code default as canonical text, or null.</param>
internal sealed record FlagDeclaration(string Key, FlagValueType Type, string? Description, string? Group, string? Default)
{
    /// <summary>True when the client endpoint may give the value (plan 9).</summary>
    public bool Public { get; init; }

    /// <summary>The limits of the value.</summary>
    public FlagLimits Limits { get; init; } = FlagLimits.None;

    /// <summary>The regular expression of a string, with a timeout of 100 ms. Declared keys only.</summary>
    public Regex? Pattern { get; init; }

    /// <summary>The check of a JSON value. Declared keys only.</summary>
    public Func<JsonElement, string?>? Validate { get; init; }
}

/// <summary>A problem that a rule reported.</summary>
internal sealed record FlagIssue(string Key, string Message, bool IsError);
