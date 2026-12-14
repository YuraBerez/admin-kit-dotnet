using System.Globalization;
using System.Net.Mail;
using System.Text.RegularExpressions;
using AdminKit.Modules;

namespace AdminKit.Users;

/// <summary>
/// The rules of the user writes, used by the detail page (before a call) and by
/// <see cref="AdminUserService"/> (again, before the permission check): the field value checks per
/// kind, the form text of a value, the new email and the reason. A failed check gives an
/// <see cref="AdminKitStrings"/> key; a message never holds the value (it can be personal data).
/// </summary>
internal static class AdminUserEdits
{
    public const string FieldNotEditable = "UserFieldNotEditable";
    public const string FieldRequired = "UserFieldRequired";
    public const string FieldTooLong = "UserFieldTooLong";
    public const string FieldPattern = "UserFieldPattern";
    public const string FieldInvalid = "UserFieldInvalid";
    public const string FieldRange = "UserFieldRange";
    public const string FieldChoice = "UserFieldChoice";
    public const string FieldUrl = "UserFieldUrl";
    public const string EmailInvalid = "UserEmailInvalid";
    public const string EmailSame = "UserEmailSame";
    public const string ReasonRequired = "UserReasonRequired";
    public const string ReasonTooLong = "UserReasonTooLong";

    /// <summary>The longest new email (RFC 5321 path limit).</summary>
    public const int MaxEmailLength = 254;

    /// <summary>The longest reason: the limit of the audit reason, as in the action runner.</summary>
    public const int MaxReasonLength = AdminActionRunner.MaxReasonLength;

    private const string DateFormat = "yyyy-MM-dd";
    private static readonly string[] DateTimeFormats = ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"];

    /// <summary>The maximum length of a text field.</summary>
    public static int MaxLength(AdminUserField field) => field?.MaxLength ?? AdminUserTypeCatalog.DefaultMaxLength;

    /// <summary>
    /// The text of a value in the edit form: invariant numbers, <c>yyyy-MM-dd</c> dates, UTC times
    /// as <c>yyyy-MM-ddTHH:mm</c> (in <c>zone</c> when it is set), <c>true</c>/<c>false</c>, empty for null. A value of the wrong type
    /// gives its invariant text.
    /// </summary>
    public static string ToText(AdminUserField field, object? value, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        return value switch
        {
            null => string.Empty,
            string s => s,
            bool b => b ? "true" : "false",
            DateOnly d => d.ToString(DateFormat, CultureInfo.InvariantCulture),
            DateTimeOffset t => (zone is null ? t.UtcDateTime : TimeZoneInfo.ConvertTime(t, zone).DateTime).ToString(DateTimeFormats[0], CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
    }

    /// <summary>
    /// Parses the form text of a field into the value type of its kind. Empty (or white space)
    /// gives null; single-line text is trimmed. False when the text does not parse.
    /// </summary>
    public static bool TryParse(AdminUserField field, string? text, out object? value, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var trimmed = text.Trim();
        switch (field.Kind)
        {
            case AdminUserFieldKind.MultilineText:
                value = text;
                return true;
            case AdminUserFieldKind.Text or AdminUserFieldKind.Phone or AdminUserFieldKind.Url or AdminUserFieldKind.Choice:
                value = trimmed;
                return true;
            case AdminUserFieldKind.Boolean when trimmed is "true" or "false":
                value = trimmed == "true";
                return true;
            case AdminUserFieldKind.WholeNumber when long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n):
                value = n;
                return true;
            case AdminUserFieldKind.DecimalNumber when decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d):
                value = d;
                return true;
            case AdminUserFieldKind.Date when DateOnly.TryParseExact(trimmed, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date):
                value = date;
                return true;
            case AdminUserFieldKind.DateTime when DateTime.TryParseExact(trimmed, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time):
                value = new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), zone?.GetUtcOffset(time) ?? TimeSpan.Zero);
                return true;
            default:
                return false;
        }
    }

    /// <summary>The error key of a new value of a field, or null when the value is valid.</summary>
    public static string? Check(AdminUserField field, object? value)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!field.Editable)
        {
            return FieldNotEditable;
        }

        if (value is null || (value is string blank && string.IsNullOrWhiteSpace(blank)))
        {
            return field.Required ? FieldRequired : value is null ? null : FieldInvalid;
        }

        return field.Kind switch
        {
            AdminUserFieldKind.Text or AdminUserFieldKind.MultilineText or AdminUserFieldKind.Phone or AdminUserFieldKind.Url =>
                value is string s ? CheckText(field, s) : FieldInvalid,
            AdminUserFieldKind.Boolean => value is bool ? null : FieldInvalid,
            AdminUserFieldKind.WholeNumber => value is long ? CheckRange(field, value) : FieldInvalid,
            AdminUserFieldKind.DecimalNumber => value is decimal ? CheckRange(field, value) : FieldInvalid,
            AdminUserFieldKind.Date => value is DateOnly ? CheckRange(field, value) : FieldInvalid,
            AdminUserFieldKind.DateTime => value is DateTimeOffset ? CheckRange(field, value) : FieldInvalid,
            AdminUserFieldKind.Choice => value is string c && field.Choices.Any(x => string.Equals(x.Value, c, StringComparison.Ordinal)) ? null : FieldChoice,
            _ => FieldInvalid,
        };
    }

    /// <summary>
    /// The error key of a new email, or null: trimmed by the caller, 1 to 254 characters, one
    /// <c>@</c>, a dot inside the domain, an address that <see cref="MailAddress"/> reads as it is,
    /// and not the current email (case-insensitive).
    /// </summary>
    public static string? CheckEmail(string? email, string? current)
    {
        if (email is not { Length: > 0 and <= MaxEmailLength } || !string.Equals(email, email.Trim(), StringComparison.Ordinal))
        {
            return EmailInvalid;
        }

        var at = email.IndexOf('@', StringComparison.Ordinal);
        var domain = at < 0 ? string.Empty : email[(at + 1)..];
        if (at <= 0 || email.IndexOf('@', at + 1) >= 0 || domain.IndexOf('.', StringComparison.Ordinal) is <= 0 || domain.EndsWith('.')
            || !MailAddress.TryCreate(email, out var address) || !string.Equals(address.Address, email, StringComparison.Ordinal))
        {
            return EmailInvalid;
        }

        return current is not null && string.Equals(email, current.Trim(), StringComparison.OrdinalIgnoreCase) ? EmailSame : null;
    }

    /// <summary>The error key of a reason, or null. <paramref name="trimmed"/> is the reason as it is stored (null when empty).</summary>
    public static string? CheckReason(string? reason, bool required, out string? trimmed)
    {
        trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is null)
        {
            return required ? ReasonRequired : null;
        }

        return trimmed.Length > MaxReasonLength ? ReasonTooLong : null;
    }

    private static string? CheckText(AdminUserField field, string value)
    {
        if (value.Length > MaxLength(field))
        {
            return FieldTooLong;
        }

        if (field.Kind == AdminUserFieldKind.Url && AdminUserValues.SafeLink(value) is null)
        {
            return FieldUrl;
        }

        if (field.Pattern is { } pattern)
        {
            try
            {
                // The pattern comes from host code and compiled on start; the timeout stops a slow match (ReDoS).
                return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, AdminUserTypeCatalog.PatternTimeout) ? null : FieldPattern;
            }
            catch (RegexMatchTimeoutException)
            {
                return FieldPattern;
            }
        }

        return null;
    }

    private static string? CheckRange(AdminUserField field, object value)
    {
        var comparable = (IComparable)value;
        return (field.Min is not null && comparable.CompareTo(field.Min) < 0) || (field.Max is not null && comparable.CompareTo(field.Max) > 0) ? FieldRange : null;
    }
}
