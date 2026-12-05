using System.Globalization;
using System.Text.Json;
using AdminKit.Modules;
using Microsoft.Extensions.Localization;

namespace AdminKit.Entities;

/// <summary>
/// Shows and parses the values of entity members. The list cuts a text at 200 characters and shows
/// a JSON value as <c>{…}</c>; the detail page shows the full value. Numbers and times are
/// invariant; a time is UTC. A filter value is text that the admin typed or that the query string
/// holds: it is parsed for the kind of its column, and a value that does not parse is no filter.
/// </summary>
internal sealed class AdminEntityValues(AdminModuleStrings text, IStringLocalizer<AdminKitStrings> strings)
{
    public const string Empty = "—";

    /// <summary>The text of a sensitive value that the admin may not see.</summary>
    public const string MaskedText = "***";

    /// <summary>The longest text of a list cell.</summary>
    public const int ListLength = 200;

    /// <summary>The value of a sensitive member that was not loaded.</summary>
    public static readonly object Masked = new();

    /// <summary>A label (entity name, column, field, child table, enum name) in the strings of the entity.</summary>
    public string Label(AdminEntity entity, string label)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return text.Text(label, entity.Strings);
    }

    /// <summary>The value as text; <paramref name="list"/> gives the short form of the list.</summary>
    public string Format(AdminEntity entity, AdminEntityMember member, object? value, bool list)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (ReferenceEquals(value, Masked))
        {
            return MaskedText;
        }

        if (value is null)
        {
            return Empty;
        }

        switch (member.Kind)
        {
            case AdminEntityKind.Boolean when value is bool b:
                return strings[b ? "UserValueYes" : "UserValueNo"];
            case AdminEntityKind.Choice when value is Enum e:
                return Label(entity, e.ToString());
            case AdminEntityKind.Json:
                return list ? "{…}" : JsonText(value);
            case AdminEntityKind.Text when list:
                var s = Invariant(value) ?? string.Empty;
                return s.Length > ListLength ? string.Concat(s.AsSpan(0, ListLength), "…") : s;
            default:
                return Invariant(value) ?? Empty;
        }
    }

    /// <summary>A value as invariant text: a time in UTC (<c>yyyy-MM-dd HH:mm</c>), a pair with six decimals.</summary>
    public static string? Invariant(object? value) => value switch
    {
        null => null,
        DateTime t => (t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateTimeOffset t => t.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm", CultureInfo.InvariantCulture),
        Guid g => g.ToString("D"),
        AdminLatLng p => string.Create(CultureInfo.InvariantCulture, $"{p.Lat:F6}, {p.Lng:F6}"),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static string JsonText(object value) => value switch
    {
        JsonDocument d => d.RootElement.GetRawText(),
        JsonElement e => e.GetRawText(),
        _ => Invariant(value) ?? string.Empty,
    };

    /// <summary>
    /// Parses filter text for the column: a value of its type without nullable, or null. A date
    /// without a time is the start of the day, or the end of the day with <paramref name="upper"/>.
    /// </summary>
    public static object? Parse(AdminEntityMember member, string? input, bool upper = false)
    {
        ArgumentNullException.ThrowIfNull(member);
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > AdminEntityQuery.MaxSearchLength)
        {
            return null;
        }

        var type = member.Underlying;
        var invariant = CultureInfo.InvariantCulture;
        switch (member.Kind)
        {
            case AdminEntityKind.Text:
                return value;
            case AdminEntityKind.Boolean:
                return value switch { "true" => true, "false" => false, _ => null };
            case AdminEntityKind.Choice:
                return Enum.GetNames(type).Contains(value, StringComparer.Ordinal) ? Enum.Parse(type, value) : null;
            case AdminEntityKind.Id:
                return Guid.TryParseExact(value, "D", out var guid) ? guid : null;
            case AdminEntityKind.Number:
                return Number(type, value);
            case AdminEntityKind.Date:
                return DateOnly.TryParseExact(value, "yyyy-MM-dd", invariant, DateTimeStyles.None, out var date) ? date : null;
            case AdminEntityKind.Time:
                return TimeOnly.TryParseExact(value, "HH:mm", invariant, DateTimeStyles.None, out var time) ? time : null;
            case AdminEntityKind.DateTime:
                var styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
                DateTime utc;
                if (DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm", invariant, styles, out var exact))
                {
                    utc = exact;
                }
                else if (DateTime.TryParseExact(value, "yyyy-MM-dd", invariant, styles, out var day))
                {
                    utc = upper ? day.AddDays(1).AddTicks(-1) : day;
                }
                else
                {
                    return null;
                }

                // Each branch boxes on its own: a conditional of the two types would convert a DateTime to a DateTimeOffset.
                if (type == typeof(DateTimeOffset))
                {
                    return new DateTimeOffset(utc, TimeSpan.Zero);
                }

                return DateTime.SpecifyKind(utc, member.LocalTimestamp ? DateTimeKind.Unspecified : DateTimeKind.Utc);
            default:
                return null;
        }
    }

    private static object? Number(Type type, string value)
    {
        var invariant = CultureInfo.InvariantCulture;
        const NumberStyles integer = NumberStyles.AllowLeadingSign;
        const NumberStyles real = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        return type switch
        {
            _ when type == typeof(int) => int.TryParse(value, integer, invariant, out var i) ? i : null,
            _ when type == typeof(long) => long.TryParse(value, integer, invariant, out var l) ? l : null,
            _ when type == typeof(short) => short.TryParse(value, integer, invariant, out var s) ? s : null,
            _ when type == typeof(byte) => byte.TryParse(value, NumberStyles.None, invariant, out var b) ? b : null,
            _ when type == typeof(decimal) => decimal.TryParse(value, real, invariant, out var d) ? d : null,
            _ when type == typeof(double) => double.TryParse(value, real, invariant, out var x) && double.IsFinite(x) ? x : null,
            _ when type == typeof(float) => float.TryParse(value, real, invariant, out var f) && float.IsFinite(f) ? f : null,
            _ => null,
        };
    }

    /// <summary>The filter value as query string text (the inverse of <see cref="Parse"/> for the kinds in the URL).</summary>
    public static string? Text(object? value) => value switch
    {
        null => null,
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        _ => Invariant(value),
    };
}
