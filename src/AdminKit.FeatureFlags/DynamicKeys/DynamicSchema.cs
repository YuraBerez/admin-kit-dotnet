using System.Text.Json;

namespace AdminKit.FeatureFlags;

/// <summary>
/// The stored schema of a dynamic key (plan 3.4), as the JSON in the column <c>value_schema</c>:
/// <c>{ "type", "min", "max", "maxLength", "maxBytes", "description", "public" }</c>, only the members
/// that apply to the type. A dynamic key has no pattern and no check delegate.
/// </summary>
/// <param name="Type">The value type. It cannot change after the create.</param>
/// <param name="Limits">The limits of the type.</param>
/// <param name="Description">A text for the page, or null.</param>
/// <param name="Public">True when the client endpoint gives the value.</param>
internal sealed record DynamicSchema(FlagValueType Type, FlagLimits Limits, string? Description, bool Public)
{
    public const int DescriptionMaxLength = 500;

    /// <summary>The problems of the schema as texts for the dialog; empty when it is valid.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>(Limits.Problems(Type));
        if (Description is { Length: > DescriptionMaxLength })
        {
            problems.Add($"The description is longer than {DescriptionMaxLength} characters.");
        }

        if (Description is not null && Description.Any(c => char.IsControl(c) && c is not '\t' and not '\n'))
        {
            problems.Add("The description has a control character.");
        }

        return problems;
    }

    /// <summary>The limits that apply to the type; the others are dropped, so the stored schema stays small and exact.</summary>
    public DynamicSchema Normalized() => this with
    {
        Limits = Type switch
        {
            FlagValueType.String => new FlagLimits(MaxLength: Limits.MaxLength),
            FlagValueType.Integer or FlagValueType.Number => new FlagLimits(Limits.Min, Limits.Max),
            FlagValueType.Json => new FlagLimits(MaxBytes: Limits.MaxBytes),
            _ => FlagLimits.None,
        },
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
    };

    /// <summary>The declaration that the checks of a dynamic key use: the same code as a declared key, with no pattern.</summary>
    public FlagDeclaration ToDeclaration(string fullKey) =>
        new(fullKey, Type, Description, null, null) { Public = Public, Limits = Limits };

    /// <summary>The stored JSON.</summary>
    public string ToJson()
    {
        var schema = Normalized();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", FlagValues.StoredName(schema.Type));
            WriteNumber(writer, "min", schema.Limits.Min);
            WriteNumber(writer, "max", schema.Limits.Max);
            WriteNumber(writer, "maxLength", schema.Limits.MaxLength);
            WriteNumber(writer, "maxBytes", schema.Limits.MaxBytes);
            if (schema.Description is not null)
            {
                writer.WriteString("description", schema.Description);
            }

            writer.WriteBoolean("public", schema.Public);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The members for an audit entry.</summary>
    public IReadOnlyDictionary<string, object?> ToAudit()
    {
        var schema = Normalized();
        var audit = new Dictionary<string, object?>
        {
            ["type"] = FlagValues.StoredName(schema.Type),
            ["min"] = schema.Limits.Min is { } min ? FlagValues.Format(min) : null,
            ["max"] = schema.Limits.Max is { } max ? FlagValues.Format(max) : null,
            ["maxLength"] = schema.Limits.MaxLength,
            ["maxBytes"] = schema.Limits.MaxBytes,
            ["description"] = schema.Description,
            ["public"] = schema.Public,
        };
        return audit;
    }

    /// <summary>Reads the stored JSON. False for a text that is not a valid schema (the row is then ignored).</summary>
    public static bool TryParse(string? json, out DynamicSchema schema)
    {
        schema = new DynamicSchema(FlagValueType.Bool, FlagLimits.None, null, false);
        if (string.IsNullOrEmpty(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String
                || FlagValues.FromStoredName(typeElement.GetString()) is not { } type)
            {
                return false;
            }

            var limits = new FlagLimits(ReadDecimal(root, "min"), ReadDecimal(root, "max"), ReadInt(root, "maxLength"), ReadInt(root, "maxBytes"));
            var description = root.TryGetProperty("description", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
            var isPublic = root.TryGetProperty("public", out var flag) && flag.ValueKind == JsonValueKind.True;
            var parsed = new DynamicSchema(type, limits, description, isPublic);
            if (parsed.Problems().Count > 0)
            {
                return false;
            }

            schema = parsed;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            return false;
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, string name, decimal? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
    }

    private static decimal? ReadDecimal(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number ? element.GetDecimal() : null;

    private static int? ReadInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number ? element.GetInt32() : null;
}
