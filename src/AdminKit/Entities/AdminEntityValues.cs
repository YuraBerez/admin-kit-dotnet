using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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

    /// <summary>
    /// The value as text; <paramref name="list"/> gives the short form of the list. A mapped chip shows its label, and a
    /// select shows the label of the option (<paramref name="choices"/>: the loaded options; the static options without it).
    /// </summary>
    public string Format(AdminEntity entity, AdminEntityMember member, object? value, bool list, TimeZoneInfo? zone = null, IReadOnlyList<AdminEntityChoice>? choices = null)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (ReferenceEquals(value, Masked))
        {
            return MaskedText;
        }

        if (member.Chips?.Find(value) is { Label: { } chipLabel })
        {
            return Label(entity, chipLabel);
        }

        if (value is null)
        {
            return Empty;
        }

        if (AdminEntitySelect.Find(choices ?? member.Select?.Known, value) is { } choice)
        {
            return Label(entity, choice.Label);
        }

        if (value is AdminEntityDisplay reference)
        {
            // The display text of the target row. A hidden target (the admin may not read it) shows the
            // short key, the same as an unknown key. A row that is not found shows "(deleted) <short key>".
            var key = AdminKit.Components.AdminId.Short(Invariant(reference.Key));
            string shown;
            if (reference.Text is { } name)
            {
                shown = name;
            }
            else if (key.Length == 0)
            {
                shown = Empty;
            }
            else
            {
                shown = reference.Hidden ? key : strings["EntityReferenceDeleted", key].Value;
            }
            return list && shown.Length > ListLength ? string.Concat(shown.AsSpan(0, ListLength), "…") : shown;
        }

        switch (member.Kind)
        {
            case AdminEntityKind.Boolean when value is bool b:
                return strings[b ? "UserValueYes" : "UserValueNo"];
            case AdminEntityKind.Choice when value is Enum e:
                return Label(entity, e.ToString());
            case AdminEntityKind.Json:
                return list ? "{…}" : JsonText(value);
            case AdminEntityKind.DateTime when InZone(member, zone) is { } local && value is DateTime or DateTimeOffset:
                return ZoneText(Invariant(value) ?? string.Empty, local);
            case AdminEntityKind.Text when list:
                var s = Invariant(value) ?? string.Empty;
                return s.Length > ListLength ? string.Concat(s.AsSpan(0, ListLength), "…") : s;
            default:
                return Invariant(value) ?? Empty;
        }
    }

    /// <summary>
    /// The tone of the status chip of a value, or null when the member shows no chip: no chip map, a masked value, or
    /// an empty value that is not mapped.
    /// </summary>
    public static AdminKit.Components.AdminStatusTone? ChipTone(AdminEntityMember member, object? value)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.Chips is not { } chips || ReferenceEquals(value, Masked))
        {
            return null;
        }

        return chips.Find(value) is { } chip ? chip.Tone : value is null ? null : chips.DefaultTone;
    }

    /// <summary>The zone to show a date and time in, or null when the member shows UTC (no zone, the zone is UTC, or a local timestamp column).</summary>
    private static TimeZoneInfo? InZone(AdminEntityMember member, TimeZoneInfo? zone) =>
        zone is null || member.LocalTimestamp || zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime ? null : zone;

    /// <summary>
    /// The time zone text of a date and time value as the list and the detail page show it: <c>UTC</c>, or
    /// the offset of that value in the admin zone (<c>UTC+03:00</c>, correct for the date of the value). Null
    /// for another kind, a local timestamp column or an empty value.
    /// </summary>
    /// <param name="member">The member.</param>
    /// <param name="zone">The admin time zone.</param>
    /// <param name="value">The value of the member.</param>
    /// <returns>The text, or null.</returns>
    public static string? ZoneOffsetText(AdminEntityMember member, TimeZoneInfo? zone, object? value)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.Kind != AdminEntityKind.DateTime || member.LocalTimestamp || value is not (DateTime or DateTimeOffset))
        {
            return null;
        }

        if (InZone(member, zone) is not { } local)
        {
            return "UTC";
        }

        var utc = value is DateTimeOffset o ? o : new DateTimeOffset(((DateTime)value).Kind == DateTimeKind.Local ? ((DateTime)value).ToUniversalTime() : DateTime.SpecifyKind((DateTime)value, DateTimeKind.Utc));
        return OffsetText(local.GetUtcOffset(utc));
    }

    /// <summary>The header text of a date and time column: <c>UTC</c>, or the zone ID. Null when the column shows no zone.</summary>
    /// <param name="member">The member.</param>
    /// <param name="zone">The admin time zone.</param>
    /// <returns>The text, or null.</returns>
    public static string? ZoneName(AdminEntityMember member, TimeZoneInfo? zone)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.Kind != AdminEntityKind.DateTime || member.LocalTimestamp)
        {
            return null;
        }

        return InZone(member, zone)?.Id ?? "UTC";
    }

    /// <summary>The text <c>UTC+hh:mm</c> of an offset.</summary>
    /// <param name="offset">The offset.</param>
    /// <returns>The text.</returns>
    public static string OffsetText(TimeSpan offset) =>
        "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    private static string ZoneText(string utcText, TimeZoneInfo zone) =>
        DateTime.TryParseExact(utcText, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var utc)
            ? TimeZoneInfo.ConvertTimeFromUtc(utc, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : utcText;

    /// <summary>The input text of a date and time field in the admin time zone, from the UTC text of the value.</summary>
    public static string ToZoneInput(AdminEntityMember member, string utcText, TimeZoneInfo? zone)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(utcText);
        return member.Kind == AdminEntityKind.DateTime && InZone(member, zone) is { } local ? ZoneText(utcText, local) : utcText;
    }

    /// <summary>
    /// The UTC text of a date and time that the admin typed in the admin time zone, or null when the
    /// text is not a time of that zone (a clock change skips it). A date without a time is the start
    /// of that day in the zone. Text that does not parse stays as it is, so step 1 reports it.
    /// </summary>
    public static string? FromZoneInput(AdminEntityMember member, string text, TimeZoneInfo? zone)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(text);
        if (member.Kind != AdminEntityKind.DateTime || InZone(member, zone) is not { } local || string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var invariant = CultureInfo.InvariantCulture;
        if (!DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm", invariant, DateTimeStyles.None, out var typed)
            && !DateTime.TryParseExact(text, "yyyy-MM-dd", invariant, DateTimeStyles.None, out typed))
        {
            return text;
        }

        return local.IsInvalidTime(typed) ? null : TimeZoneInfo.ConvertTimeToUtc(typed, local).ToString("yyyy-MM-dd HH:mm", invariant);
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
            _ when type == typeof(uint) => uint.TryParse(value, NumberStyles.None, invariant, out var u) ? u : null,
            _ when type == typeof(ulong) => ulong.TryParse(value, NumberStyles.None, invariant, out var ul) ? ul : null,
            _ when type == typeof(decimal) => decimal.TryParse(value, real, invariant, out var d) ? d : null,
            _ when type == typeof(double) => double.TryParse(value, real, invariant, out var x) && double.IsFinite(x) ? x : null,
            _ when type == typeof(float) => float.TryParse(value, real, invariant, out var f) && float.IsFinite(f) ? f : null,
            _ => null,
        };
    }

    /// <summary>The largest JSON text of a form field, in UTF-8 bytes.</summary>
    public const int MaxJsonBytes = 64 * 1024;

    /// <summary>The largest text of any other form field (when neither a rule nor the EF model has a limit).</summary>
    public const int MaxTextLength = 512 * 1024;

    /// <summary>A form message: an AdminKit strings key, else a strings key of the entity or the text itself.</summary>
    public string Message(AdminEntity entity, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var own = strings[message];
        return own.ResourceNotFound ? Label(entity, message) : own.Value;
    }

    /// <summary>The placeholder of a form input: the format of a date, a time or a pair; null for other kinds.</summary>
    public static string? InputHint(AdminEntityMember member) => member?.Kind switch
    {
        AdminEntityKind.DateTime => "yyyy-MM-dd HH:mm",
        AdminEntityKind.Date => "yyyy-MM-dd",
        AdminEntityKind.Time => "HH:mm",
        AdminEntityKind.LatLng => "lat, lng",
        AdminEntityKind.Id => "00000000-0000-0000-0000-000000000000",
        _ => null,
    };

    /// <summary>The value as the text of a form input (the inverse of <see cref="TryParseInput"/>).</summary>
    public static string ToText(AdminEntityMember member, object? value)
    {
        ArgumentNullException.ThrowIfNull(member);
        return value switch
        {
            null => string.Empty,
            _ when ReferenceEquals(value, Masked) => string.Empty,
            AdminEntityDisplay reference => ToText(member, reference.Key),
            string text => text,
            bool b => b ? "true" : "false",
            Enum e => e.ToString(),
            JsonDocument document => document.RootElement.GetRawText(),
            JsonElement element => element.GetRawText(),
            AdminLatLng pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Lat:R}, {pair.Lng:R}"),
            _ => Invariant(value) ?? string.Empty,
        };
    }

    /// <summary>
    /// Validation step 1: parses the text of a form input for the kind of the field. Blank text is
    /// null. Returns false when the text does not parse (for example JSON with a syntax error).
    /// </summary>
    public static bool TryParseInput(AdminEntityMember member, string? text, out object? value)
    {
        ArgumentNullException.ThrowIfNull(member);
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        switch (member.Kind)
        {
            case AdminEntityKind.Text:
                value = text;
                return true;
            case AdminEntityKind.Json:
                return TryParseJson(member, text, out value);
            case AdminEntityKind.LatLng:
                return TryParsePair(text, out value);
            default:
                value = Parse(member, text);
                return value is not null;
        }
    }

    private static bool TryParseJson(AdminEntityMember member, string text, out object? value)
    {
        value = null;
        if (Encoding.UTF8.GetByteCount(text) > MaxJsonBytes)
        {
            return false;
        }

        try
        {
            var document = JsonDocument.Parse(text);
            if (member.Underlying == typeof(JsonDocument))
            {
                value = document;
                return true;
            }

            using (document)
            {
                value = member.Underlying == typeof(JsonElement) ? document.RootElement.Clone() : text;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A pair as <c>lat, lng</c>: latitude −90 to 90, longitude −180 to 180.</summary>
    private static bool TryParsePair(string text, out object? value)
    {
        value = null;
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        const NumberStyles real = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (parts.Length != 2
            || !double.TryParse(parts[0], real, CultureInfo.InvariantCulture, out var lat)
            || !double.TryParse(parts[1], real, CultureInfo.InvariantCulture, out var lng)
            || lat is < -90 or > 90 || lng is < -180 or > 180)
        {
            return false;
        }

        value = new AdminLatLng(lat, lng);
        return true;
    }

    /// <summary>
    /// Validation steps 2 to 4 of one field value: required, the length and the precision of the EF
    /// model, the DataAnnotations of the property, and the rules of the registration. Returns the
    /// message (localized), or null when the value is valid.
    /// </summary>
    public string? Check(AdminEntity entity, AdminEntityMember member, object? value) => Check(entity, member, value, out _);

    /// <summary>
    /// As <see cref="Check(AdminEntity, AdminEntityMember, object?)"/>, with a fixed code of the failed rule in
    /// <paramref name="code"/> (<see cref="AdminEntityErrorCodes"/>): a channel that must not show the message (it can
    /// be host text) shows the code. Null when the value is valid.
    /// </summary>
    public string? Check(AdminEntity entity, AdminEntityMember member, object? value, out string? code)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(member);
        code = null;
        if (value is null)
        {
            return member.IsRequired ? Fail(AdminEntityErrorCodes.Required, strings["EntityFieldRequired"].Value, out code) : null;
        }

        if (value is string text)
        {
            var max = member.MaxLength ?? (member.Kind == AdminEntityKind.Json ? MaxJsonBytes : MaxTextLength);
            if (text.Length > max)
            {
                return Fail(AdminEntityErrorCodes.TooLong, strings["EntityFieldTooLong", max].Value, out code);
            }
        }

        if (value is decimal number && member.ModelPrecision is { } precision && !FitsPrecision(number, precision, member.ModelScale ?? 0))
        {
            return Fail(AdminEntityErrorCodes.Precision, strings["EntityFieldPrecision", precision, member.ModelScale ?? 0].Value, out code);
        }

        if (member.Attributes.Count > 0)
        {
            var results = new List<ValidationResult>();
            var context = new ValidationContext(value) { DisplayName = Label(entity, member.Label), MemberName = member.Path?[^1].Name };
            if (!Validator.TryValidateValue(value, context, results, member.Attributes))
            {
                // The text of a validation attribute is host text.
                return results[0].ErrorMessage is { } attributeText
                    ? Fail(AdminEntityErrorCodes.Pattern, attributeText, out code)
                    : Fail(AdminEntityErrorCodes.NotValid, strings["EntityFieldInvalid"].Value, out code);
            }
        }

        if (member.RuleMin is { } min && member.RuleMax is { } maxValue && value is IComparable comparable
            && (comparable.CompareTo(min) < 0 || comparable.CompareTo(maxValue) > 0))
        {
            return Fail(AdminEntityErrorCodes.Range, strings["EntityFieldRange", Invariant(min) ?? string.Empty, Invariant(maxValue) ?? string.Empty].Value, out code);
        }

        if (member.RulePattern is { } pattern && value is string patternText)
        {
            try
            {
                if (!pattern.IsMatch(patternText))
                {
                    return Fail(AdminEntityErrorCodes.Pattern, member.PatternMessage is { } message ? Label(entity, message) : strings["EntityFieldPattern"].Value, out code);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return Fail(AdminEntityErrorCodes.Pattern, strings["EntityFieldPattern"].Value, out code);
            }
        }

        return null;
    }

    private static string Fail(string code, string message, out string? codeOut)
    {
        codeOut = code;
        return message;
    }

    /// <summary>True when the number has at most <paramref name="scale"/> digits after the point and <paramref name="precision"/> digits in all.</summary>
    internal static bool FitsPrecision(decimal value, int precision, int scale)
    {
        var normalized = value / 1.000000000000000000000000000000000m;
        var digitsAfter = normalized.Scale;
        var whole = Math.Truncate(Math.Abs(normalized));
        var digitsBefore = whole == 0 ? 0 : (int)Math.Floor(Math.Log10((double)whole)) + 1;
        return digitsAfter <= scale && digitsBefore <= precision - scale;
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
