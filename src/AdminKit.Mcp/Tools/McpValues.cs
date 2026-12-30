using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;

namespace AdminKit.Mcp.Tools;

/// <summary>
/// The values of the MCP read tools: a JSON filter value to the CLR type of a column (typed, the rules of the UI
/// parser), and a stored value to JSON (ADR-0024, amendment "entity read tools").
/// </summary>
internal static partial class McpValues
{
    /// <summary>The longest text of a list value (the list rule).</summary>
    public const int ListLength = AdminEntityValues.ListLength;

    /// <summary>The longest text of a <c>get_row</c> value.</summary>
    public const int RowLength = 16_384;

    /// <summary>The text of a masked value.</summary>
    public const string MaskedText = AdminEntityValues.MaskedText;

    /// <summary>The kind as the tools name it.</summary>
    public static string KindName(AdminEntityKind kind) => kind switch
    {
        AdminEntityKind.Text => "text",
        AdminEntityKind.Number => "number",
        AdminEntityKind.Boolean => "boolean",
        AdminEntityKind.Choice => "choice",
        AdminEntityKind.DateTime => "datetime",
        AdminEntityKind.Date => "date",
        AdminEntityKind.Time => "time",
        AdminEntityKind.Id => "id",
        AdminEntityKind.Json => "json",
        AdminEntityKind.LatLng => "latlng",
        _ => "unsupported",
    };

    /// <summary>The filter kind as the tools name it.</summary>
    public static string? FilterName(AdminFilterKind? kind) => kind switch
    {
        AdminFilterKind.Exact => "exact",
        AdminFilterKind.Contains => "contains",
        AdminFilterKind.Range => "range",
        _ => null,
    };

    /// <summary>
    /// A filter value of the column, of its type without nullable. <paramref name="upper"/>: a date-only bound of a date
    /// and time column is the end of the day (else the start).
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>invalid_argument</c> with <paramref name="path"/>.</exception>
    public static object FromJson(AdminEntityMember column, JsonElement value, string path, bool upper = false)
    {
        ArgumentNullException.ThrowIfNull(column);
        var type = column.Underlying;
        var invariant = CultureInfo.InvariantCulture;
        object? result = column.Kind switch
        {
            AdminEntityKind.Text => value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 and <= McpArguments.MaxText } text ? text : null,
            AdminEntityKind.Number => value.ValueKind == JsonValueKind.Number ? Number(type, value) : null,
            AdminEntityKind.Boolean => value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null },
            AdminEntityKind.Choice => value.ValueKind == JsonValueKind.String && Enum.GetNames(type).Contains(value.GetString(), StringComparer.Ordinal)
                ? Enum.Parse(type, value.GetString()!, ignoreCase: false)
                : null,
            AdminEntityKind.Id => value.ValueKind == JsonValueKind.String && Guid.TryParseExact(value.GetString(), "D", out var guid) ? guid : null,
            AdminEntityKind.Date => value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", invariant, DateTimeStyles.None, out var date) ? date : null,
            AdminEntityKind.Time => value.ValueKind == JsonValueKind.String && TimeOnly.TryParseExact(value.GetString(), ["HH:mm", "HH:mm:ss"], invariant, DateTimeStyles.None, out var time) ? time : null,
            AdminEntityKind.DateTime => value.ValueKind == JsonValueKind.String ? Moment(column, value.GetString()!, upper) : null,
            _ => null,
        };
        return result ?? throw McpArguments.Invalid(path);
    }

    private static object? Number(Type type, JsonElement value)
    {
        object? result = type switch
        {
            _ when type == typeof(int) => value.TryGetInt32(out var i) ? i : null,
            _ when type == typeof(long) => value.TryGetInt64(out var l) ? l : null,
            _ when type == typeof(short) => value.TryGetInt16(out var s) ? s : null,
            _ when type == typeof(byte) => value.TryGetByte(out var b) ? b : null,
            _ when type == typeof(uint) => value.TryGetUInt32(out var u) ? u : null,
            _ when type == typeof(ulong) => value.TryGetUInt64(out var ul) ? ul : null,
            _ when type == typeof(decimal) => value.TryGetDecimal(out var d) ? d : null,
            _ when type == typeof(double) => value.TryGetDouble(out var x) && double.IsFinite(x) ? x : null,
            _ when type == typeof(float) => value.TryGetSingle(out var f) && float.IsFinite(f) ? f : null,
            _ => null,
        };
        return result;
    }

    // ISO 8601 with Z or an offset, converted to UTC; a date only is the start (or the end) of the UTC day.
    private static object? Moment(AdminEntityMember column, string text, bool upper)
    {
        DateTime utc;
        if (DayRule().IsMatch(text) && DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day))
        {
            utc = upper ? day.AddDays(1).AddTicks(-1) : day;
        }
        else if (MomentRule().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment))
        {
            utc = moment.UtcDateTime;
        }
        else
        {
            return null;
        }

        if (column.Underlying == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(utc, TimeSpan.Zero);
        }

        return DateTime.SpecifyKind(utc, column.LocalTimestamp ? DateTimeKind.Unspecified : DateTimeKind.Utc);
    }

    /// <summary>
    /// A stored value as JSON. A masked value is <c>"***"</c> (<paramref name="masked"/>); a text over <paramref name="cap"/>
    /// characters is cut, and JSON over the cap in a list (<paramref name="list"/>) is null (<paramref name="truncated"/>).
    /// </summary>
    /// <param name="value">The stored value.</param>
    /// <param name="cap">The longest text.</param>
    /// <param name="list">True for a list value (JSON over the cap is null).</param>
    /// <param name="masked">True when the value is masked.</param>
    /// <param name="truncated">True when the value was cut.</param>
    /// <param name="json">True for a text member of the JSON kind: the text is the raw JSON.</param>
    public static JsonNode? ToJson(object? value, int cap, bool list, out bool masked, out bool truncated, bool json = false)
    {
        masked = false;
        truncated = false;
        switch (value)
        {
            case null:
                return null;
            case var m when ReferenceEquals(m, AdminEntityValues.Masked):
                masked = true;
                return JsonValue.Create(MaskedText);
            case AdminEntityDisplay display:
                var text = display.Text is null ? null : Cut(display.Text, cap, out truncated);
                return new JsonObject
                {
                    ["key"] = ToJson(display.Key, cap, list, out _, out _),
                    ["text"] = display.Hidden ? null : text,
                    ["hidden"] = display.Hidden,
                };
            case string s when json:
                return Json(s, list ? cap : int.MaxValue, list, out truncated);
            case string s:
                return JsonValue.Create(Cut(s, cap, out truncated));
            case JsonDocument document:
                return Json(document.RootElement.GetRawText(), list ? cap : int.MaxValue, list, out truncated);
            case JsonElement element:
                return Json(element.GetRawText(), list ? cap : int.MaxValue, list, out truncated);
            case bool b:
                return JsonValue.Create(b);
            case Enum e:
                return Enum.IsDefined(e.GetType(), e) ? JsonValue.Create(e.ToString()) : JsonValue.Create(Convert.ToInt64(e, CultureInfo.InvariantCulture));
            case DateTime t:
                return JsonValue.Create(Iso(t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t));
            case DateTimeOffset t:
                return JsonValue.Create(Iso(t.UtcDateTime));
            case DateOnly d:
                return JsonValue.Create(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            case TimeOnly t:
                return JsonValue.Create(t.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
            case Guid g:
                return JsonValue.Create(g.ToString("D"));
            case AdminLatLng p:
                return new JsonObject { ["lat"] = p.Lat, ["lng"] = p.Lng };
            case double x:
                return double.IsFinite(x) ? JsonValue.Create(x) : JsonValue.Create(x.ToString(CultureInfo.InvariantCulture));
            case float f:
                return float.IsFinite(f) ? JsonValue.Create(f) : JsonValue.Create(f.ToString(CultureInfo.InvariantCulture));
            case int or long or short or byte or uint or ulong or decimal or sbyte or ushort:
                return JsonNode.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
            default:
                return JsonValue.Create(Cut(AdminEntityValues.Invariant(value) ?? string.Empty, cap, out truncated));
        }
    }

    /// <summary>A UTC time as ISO 8601 with <c>Z</c>, with seconds, and with the fraction only when it is not zero.</summary>
    public static string Iso(DateTime utc)
    {
        var text = utc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var fraction = utc.Ticks % TimeSpan.TicksPerSecond;
        if (fraction != 0)
        {
            text += "." + fraction.ToString("0000000", CultureInfo.InvariantCulture).TrimEnd('0');
        }

        return text + "Z";
    }

    /// <summary>The text cut to <paramref name="cap"/> characters (never inside a surrogate pair).</summary>
    public static string Cut(string text, int cap, out bool truncated)
    {
        ArgumentNullException.ThrowIfNull(text);
        truncated = text.Length > cap;
        if (!truncated)
        {
            return text;
        }

        var length = char.IsHighSurrogate(text[cap - 1]) ? cap - 1 : cap;
        return text[..length];
    }

    private static JsonNode? Json(string raw, int cap, bool list, out bool truncated)
    {
        truncated = list && raw.Length > cap;
        if (truncated)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(raw);
        }
        catch (JsonException)
        {
            return JsonValue.Create(raw);
        }
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DayRule();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MomentRule();
}
