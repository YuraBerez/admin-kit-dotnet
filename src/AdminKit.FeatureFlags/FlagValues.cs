using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdminKit.FeatureFlags;

/// <summary>Parse, check and format of values (plan 3.2). The texts are for the admin; they never contain a value.</summary>
internal static class FlagValues
{
    /// <summary>The time that a <c>Pattern</c> has for one match (plan 3.2).</summary>
    public static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(100);

    private const NumberStyles IntegerStyle = NumberStyles.AllowLeadingSign;
    private const NumberStyles NumberStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    /// <summary>The stored name of a type (column <c>value_type</c>).</summary>
    public static string StoredName(FlagValueType type) => type switch
    {
        FlagValueType.Bool => "bool",
        FlagValueType.String => "string",
        FlagValueType.Integer => "integer",
        FlagValueType.Number => "number",
        FlagValueType.Json => "json",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>The type of a stored name, or null.</summary>
    public static FlagValueType? FromStoredName(string? name) => name switch
    {
        "bool" => FlagValueType.Bool,
        "string" => FlagValueType.String,
        "integer" => FlagValueType.Integer,
        "number" => FlagValueType.Number,
        "json" => FlagValueType.Json,
        _ => null,
    };

    public static string Format(bool value) => value ? "true" : "false";

    public static string Format(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The canonical text of a number: no exponent, no trailing zero, no sign for zero.</summary>
    public static string Format(decimal value) =>
        value == 0m ? "0" : value.ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>Parses an admin input to the canonical text, or gives the error text.</summary>
    public static bool TryParse(FlagDeclaration declaration, string? text, out string canonical, out string? error)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        canonical = string.Empty;
        error = null;
        return declaration.Type switch
        {
            FlagValueType.Bool => TryParseBool(text, out canonical, out error),
            FlagValueType.String => TryParseString(declaration, text, out canonical, out error),
            FlagValueType.Integer => TryParseInteger(declaration.Limits, text, out canonical, out error),
            FlagValueType.Number => TryParseNumber(declaration.Limits, text, out canonical, out error),
            FlagValueType.Json => TryParseJson(declaration, text, out canonical, out error),
            _ => Fail("The value type is not supported.", out error),
        };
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

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }

    private static bool TryParseBool(string? text, out string canonical, out string? error)
    {
        error = null;
        if (bool.TryParse(text?.Trim(), out var value))
        {
            canonical = Format(value);
            return true;
        }

        canonical = string.Empty;
        return Fail("The value must be true or false.", out error);
    }

    private static bool TryParseString(FlagDeclaration declaration, string? text, out string canonical, out string? error)
    {
        canonical = string.Empty;
        error = null;
        if (text is null)
        {
            return Fail("A text is required.", out error);
        }

        var limit = declaration.Limits.EffectiveMaxLength;
        if (text.Length > limit)
        {
            return Fail($"The text is longer than {limit.ToString(CultureInfo.InvariantCulture)} characters.", out error);
        }

        if (Encoding.UTF8.GetByteCount(text) > FlagLimits.HardMaxBytes)
        {
            return Fail("The text is longer than 16 KB.", out error);
        }

        if (text.Any(c => char.IsControl(c) && c is not '\t' and not '\n'))
        {
            return Fail("The text has a control character.", out error);
        }

        if (declaration.Pattern is { } pattern)
        {
            try
            {
                if (!pattern.IsMatch(text))
                {
                    return Fail("The text does not match the required pattern.", out error);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return Fail("The text could not be checked against the required pattern.", out error);
            }
        }

        canonical = text;
        return true;
    }

    private static bool TryParseInteger(FlagLimits limits, string? text, out string canonical, out string? error)
    {
        canonical = string.Empty;
        if (!long.TryParse(text?.Trim(), IntegerStyle, CultureInfo.InvariantCulture, out var value))
        {
            return Fail("The value must be a whole number.", out error);
        }

        if (!InRange(limits, value, out error))
        {
            return false;
        }

        canonical = Format(value);
        return true;
    }

    private static bool TryParseNumber(FlagLimits limits, string? text, out string canonical, out string? error)
    {
        canonical = string.Empty;
        if (!decimal.TryParse(text?.Trim(), NumberStyle, CultureInfo.InvariantCulture, out var value))
        {
            return Fail("The value must be a number.", out error);
        }

        if (!InRange(limits, value, out error))
        {
            return false;
        }

        canonical = Format(value);
        return true;
    }

    private static bool InRange(FlagLimits limits, decimal value, out string? error)
    {
        error = null;
        if (limits.Min is { } min && value < min)
        {
            return Fail($"The value must be at least {Format(min)}.", out error);
        }

        if (limits.Max is { } max && value > max)
        {
            return Fail($"The value must be at most {Format(max)}.", out error);
        }

        return true;
    }

    private static bool TryParseJson(FlagDeclaration declaration, string? text, out string canonical, out string? error)
    {
        canonical = string.Empty;
        var limit = declaration.Limits.EffectiveMaxBytes;
        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail("A JSON value is required.", out error);
        }

        if (Encoding.UTF8.GetByteCount(text) > limit)
        {
            return Fail($"The JSON is longer than {limit.ToString(CultureInfo.InvariantCulture)} bytes.", out error);
        }

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = FlagLimits.MaxJsonDepth });
            if (declaration.Validate is { } validate && Check(validate, document.RootElement) is { } problem)
            {
                return Fail(problem, out error);
            }

            canonical = Minify(document.RootElement);
        }
        catch (JsonException ex)
        {
            var line = ((ex.LineNumber ?? 0) + 1).ToString(CultureInfo.InvariantCulture);
            var position = ((ex.BytePositionInLine ?? 0) + 1).ToString(CultureInfo.InvariantCulture);
            return Fail($"The JSON is not valid (line {line}, position {position}).", out error);
        }

        if (Encoding.UTF8.GetByteCount(canonical) > limit)
        {
            canonical = string.Empty;
            return Fail($"The JSON is longer than {limit.ToString(CultureInfo.InvariantCulture)} bytes.", out error);
        }

        error = null;
        return true;
    }

    // A host check that throws must not break the poller or the page: the value counts as not valid.
    private static string? Check(Func<JsonElement, string?> validate, JsonElement root)
    {
        try
        {
            return validate(root);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return "The value could not be checked.";
        }
    }

    /// <summary>The JSON text of a value with no white space. The text is written for JSON, not for HTML; the page encodes it.</summary>
    internal static string Minify(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
