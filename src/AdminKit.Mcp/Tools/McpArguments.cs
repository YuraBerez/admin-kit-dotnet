using System.Text.Json;
using System.Text.RegularExpressions;
using AdminKit.Mcp.Pipeline;

namespace AdminKit.Mcp.Tools;

/// <summary>
/// The strict reader of the arguments of a tool (the SDK does not check them against the input schema). An unknown
/// key gives <c>invalid_argument</c> with no <c>argument</c> (client text is not echoed); a wrong JSON type, a value out
/// of its bounds or a text that is too long gives it with the key path of the tool definition. The error never has a value.
/// </summary>
internal sealed partial class McpArguments
{
    /// <summary>The longest entity key.</summary>
    public const int EntityKeyLength = 40;

    /// <summary>The longest column or field key.</summary>
    public const int MemberKeyLength = 50;

    /// <summary>The longest text argument (a search, a filter value, a row ID).</summary>
    public const int MaxText = 200;

    public const string EntityPattern = "^[a-z][a-z0-9_]{0,39}$";

    public const string MemberPattern = "^[a-z][a-z0-9_]{0,49}$";

    private readonly IReadOnlyDictionary<string, JsonElement> _values;

    private McpArguments(IReadOnlyDictionary<string, JsonElement> values) => _values = values;

    /// <summary>Reads the arguments; null is an empty object.</summary>
    /// <exception cref="AdminMcpRefusal"><c>invalid_argument</c> with no argument for a key that is not in <paramref name="keys"/>.</exception>
    public static McpArguments Read(IDictionary<string, JsonElement>? arguments, IReadOnlyCollection<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, value) in arguments ?? new Dictionary<string, JsonElement>())
        {
            if (!keys.Contains(key))
            {
                // An unknown name is client text: it is never echoed.
                throw Invalid(null);
            }

            values[key] = value;
        }

        return new McpArguments(values);
    }

    /// <summary>The key when it is a safe name (<c>^[a-z][a-z0-9_]{0,63}$</c>), else null: agent text is never echoed.</summary>
    public static string? SafeKey(string? key) => key is not null && KeyRule().IsMatch(key) ? key : null;

    public static AdminMcpRefusal Invalid(string? argument) => AdminMcpRefusal.InvalidArgument(argument);

    /// <summary>The required entity key.</summary>
    public string EntityKey()
    {
        var text = String("entity", required: true, max: EntityKeyLength)!;
        return EntityRule().IsMatch(text) ? text : throw Invalid("entity");
    }

    /// <summary>A text of 1 to <paramref name="max"/> characters, or null when absent.</summary>
    public string? String(string key, bool required = false, int max = MaxText)
    {
        if (!_values.TryGetValue(key, out var value) || value.ValueKind == JsonValueKind.Null && !required)
        {
            return required ? throw Invalid(key) : null;
        }

        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text || text.Length > max)
        {
            throw Invalid(key);
        }

        return text;
    }

    /// <summary>A member key (column or field), or null when absent.</summary>
    public string? MemberKey(string key)
    {
        var text = String(key, max: MemberKeyLength);
        return text is null || MemberRule().IsMatch(text) ? text : throw Invalid(key);
    }

    public bool Bool(string key, bool fallback = false)
    {
        if (!_values.TryGetValue(key, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(key),
        };
    }

    public int Int(string key, int min, int max, int fallback)
    {
        if (!_values.TryGetValue(key, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return fallback;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= min && number <= max
            ? number
            : throw Invalid(key);
    }

    /// <summary>True when the key is present with a value that is not null.</summary>
    public bool Has(string key) => _values.TryGetValue(key, out var value) && value.ValueKind != JsonValueKind.Null;

    /// <summary>A JSON array, or null when absent.</summary>
    public JsonElement? Array(string key)
    {
        if (!_values.TryGetValue(key, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Array ? value : throw Invalid(key);
    }

    /// <summary>A JSON object, or null when absent.</summary>
    public JsonElement? Object(string key)
    {
        if (!_values.TryGetValue(key, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Object ? value : throw Invalid(key);
    }

    /// <summary>True for a safe member key.</summary>
    public static bool IsMemberKey(string key) => MemberRule().IsMatch(key);

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex KeyRule();

    [GeneratedRegex(EntityPattern, RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EntityRule();

    [GeneratedRegex(MemberPattern, RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MemberRule();
}

/// <summary>One filter of <c>search_rows</c> as the reader found it: a <c>value</c>, or a <c>min</c> and/or a <c>max</c>.</summary>
internal sealed record McpFilterArgument(string Key, JsonElement? Value, JsonElement? Min, JsonElement? Max)
{
    /// <summary>The most filters of one call.</summary>
    public const int MaxFilters = 20;

    /// <summary>Reads the shape of the <c>filters</c> object (no column check: that comes after the permission check).</summary>
    public static List<McpFilterArgument> Read(JsonElement? filters)
    {
        var result = new List<McpFilterArgument>();
        if (filters is not { } root)
        {
            return result;
        }

        foreach (var property in root.EnumerateObject())
        {
            if (!McpArguments.IsMemberKey(property.Name))
            {
                throw McpArguments.Invalid("filters");
            }

            var path = "filters." + property.Name;
            if (result.Count == MaxFilters || result.Any(f => f.Key == property.Name) || property.Value.ValueKind != JsonValueKind.Object)
            {
                throw McpArguments.Invalid(result.Count == MaxFilters ? "filters" : path);
            }

            JsonElement? value = null, min = null, max = null;
            foreach (var part in property.Value.EnumerateObject())
            {
                switch (part.Name)
                {
                    case "value" when value is null && part.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                        value = part.Value;
                        break;
                    case "min" when min is null && part.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number:
                        min = part.Value;
                        break;
                    case "max" when max is null && part.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number:
                        max = part.Value;
                        break;
                    default:
                        throw McpArguments.Invalid(McpArguments.SafeKey(part.Name) is { } name && name is "value" or "min" or "max" ? $"{path}.{name}" : path);
                }
            }

            if (value is null == (min is null && max is null))
            {
                // Exactly one of "value" and a range.
                throw McpArguments.Invalid(path);
            }

            result.Add(new McpFilterArgument(property.Name, value, min, max));
        }

        return result;
    }
}
