using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace AdminKit.FeatureFlags.Pages;

/// <summary>What an inline panel of the page does.</summary>
internal enum FlagPanelKind
{
    /// <summary>Change the value of a declared or dynamic key.</summary>
    Set,

    /// <summary>Remove an override.</summary>
    Reset,

    /// <summary>Make a dynamic key.</summary>
    Create,

    /// <summary>Change the description, the public switch and the limits of a dynamic key.</summary>
    Schema,

    /// <summary>Remove a dynamic key.</summary>
    Delete,
}

/// <summary>What the panel components share with the page: the panel and the actions of the page.</summary>
internal sealed record FlagPanelContext(
    FlagPanel Panel,
    EventCallback Save,
    EventCallback Cancel,
    EventCallback NameChanged,
    EventCallback Changed,
    string? DynamicPrefix);

/// <summary>
/// The state of one inline panel (plan 8): the value or schema that the admin types, the reason, and
/// the messages of the last save. The checks that need no database (the type, the limits) run here, so
/// the field shows its error as the admin types.
/// </summary>
internal sealed class FlagPanel(FlagPanelKind kind, string key, int? version)
{
    public FlagPanelKind Kind { get; } = kind;

    /// <summary>The full key. For a new key it is empty; the page shows the key that the name gives.</summary>
    public string Key { get; set; } = key;

    public int? Version { get; set; } = version;

    public string Reason { get; set; } = string.Empty;

    public string StateValue { get; set; } = string.Empty;

    public string StateSource { get; set; } = string.Empty;

    public List<string> Errors { get; } = [];

    public List<string> Notices { get; } = [];

    public List<string> Warnings { get; } = [];

    public bool Confirmed { get; set; }

    public bool Saving { get; set; }

    /// <summary>The declaration that checks the typed value (a declared key, or the dynamic key as its schema is typed).</summary>
    public FlagDeclaration? Declaration { get; set; }

    public FlagValueType Type { get; set; } = FlagValueType.Bool;

    public bool BoolValue { get; set; }

    public string Text { get; set; } = string.Empty;

    // A new key and the schema panel.
    public string Name { get; set; } = string.Empty;

    public string? NameError { get; set; }

    public string Description { get; set; } = string.Empty;

    public bool Public { get; set; }

    public string MinText { get; set; } = string.Empty;

    public string MaxText { get; set; } = string.Empty;

    public string MaxLengthText { get; set; } = string.Empty;

    public string MaxBytesText { get; set; } = string.Empty;

    /// <summary>The value of the key before a schema change or a delete, as text.</summary>
    public string CurrentValue { get; set; } = string.Empty;

    /// <summary>True when the delete shows the warning for a public key.</summary>
    public bool WasPublic { get; set; }

    /// <summary>The text that goes to the service for a set or a create.</summary>
    public string ValueForService => Type == FlagValueType.Bool ? FlagValues.Format(BoolValue) : Text;

    /// <summary>The most characters of a string value: the limit of the declaration, or of the draft schema of a new key.</summary>
    public int TextMaxLength => Kind == FlagPanelKind.Create
        ? (TryBuildSchema(out var schema) ? schema.Limits.EffectiveMaxLength : FlagLimits.DefaultMaxLength)
        : Declaration?.Limits.EffectiveMaxLength ?? FlagLimits.DefaultMaxLength;

    /// <summary>Clears the messages of the last save: the admin changed something, so they no longer apply.</summary>
    public void ClearResults()
    {
        Errors.Clear();
        Notices.Clear();
        Warnings.Clear();
        Confirmed = false;
    }

    /// <summary>The problem of the typed value for its type and limits, or null. A bool has none.</summary>
    public string? ValueError
    {
        get
        {
            if (Type == FlagValueType.Bool || (Declaration is null && Kind != FlagPanelKind.Create))
            {
                return null;
            }

            var declaration = Kind == FlagPanelKind.Create ? DraftDeclaration() : Declaration;
            if (declaration is null)
            {
                return null;
            }

            return FlagValues.TryParse(declaration, Text, out _, out var error) ? null : error;
        }
    }

    /// <summary>The problem of the typed limit fields, by field (<c>min</c>, <c>max</c>, <c>maxLength</c>, <c>maxBytes</c>, <c>schema</c>).</summary>
    public IReadOnlyDictionary<string, string> SchemaErrors()
    {
        var errors = new Dictionary<string, string>();
        if (!TryBuildSchema(out var schema, errors))
        {
            return errors;
        }

        foreach (var problem in schema.Problems())
        {
            errors.TryAdd("schema", problem);
        }

        if (Kind == FlagPanelKind.Schema && errors.Count == 0
            && !FlagValues.TryParse(schema.ToDeclaration(Key), CurrentValue, out _, out var current))
        {
            errors["value"] = "The current value does not pass the new limits. " + current;
        }

        return errors;
    }

    /// <summary>Reads the limit fields into a schema. False (with the field errors) when a field is not a number.</summary>
    public bool TryBuildSchema(out DynamicSchema schema, Dictionary<string, string>? errors = null)
    {
        errors ??= [];
        decimal? min = null;
        decimal? max = null;
        int? maxLength = null;
        int? maxBytes = null;
        switch (Type)
        {
            case FlagValueType.Integer:
                min = ReadWhole(MinText, "min", errors);
                max = ReadWhole(MaxText, "max", errors);
                break;
            case FlagValueType.Number:
                min = ReadDecimal(MinText, "min", errors);
                max = ReadDecimal(MaxText, "max", errors);
                break;
            case FlagValueType.String:
                maxLength = ReadInt(MaxLengthText, "maxLength", errors);
                break;
            case FlagValueType.Json:
                maxBytes = ReadInt(MaxBytesText, "maxBytes", errors);
                break;
            default:
                break;
        }

        schema = new DynamicSchema(Type, new FlagLimits(min, max, maxLength, maxBytes), Description, Public).Normalized();
        return errors.Count == 0;
    }

    private FlagDeclaration? DraftDeclaration() =>
        TryBuildSchema(out var schema) ? schema.ToDeclaration(Key.Length == 0 ? "draft" : Key) : null;

    private const string WholeNumber = "Enter a whole number.";

    private static decimal? ReadWhole(string text, string field, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        errors[field] = WholeNumber;
        return null;
    }

    private static decimal? ReadDecimal(string text, string field, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        errors[field] = "Enter a number.";
        return null;
    }

    private static int? ReadInt(string text, string field, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        errors[field] = WholeNumber;
        return null;
    }
}
