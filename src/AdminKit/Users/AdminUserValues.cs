using System.Collections.Concurrent;
using System.Globalization;
using AdminKit.Modules;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace AdminKit.Users;

/// <summary>
/// Shows the values of user fields. A value of the wrong type shows as text, with one warning per
/// field and type (never the value). A <see cref="AdminUserFieldKind.Url"/> value is a link only when
/// it is an absolute URI with the scheme http, https or mailto.
/// </summary>
internal sealed partial class AdminUserValues(AdminModuleStrings text, IStringLocalizer<AdminKitStrings> strings, ILogger<AdminUserValues> logger)
{
    public const string Empty = "—";

    private static readonly string[] LinkSchemes = [Uri.UriSchemeHttp, Uri.UriSchemeHttps, Uri.UriSchemeMailto];

    private readonly ConcurrentDictionary<(string Type, string Field), bool> _warned = new();

    /// <summary>The URI of a value that may render as a link, or null (the value then renders as text).</summary>
    public static Uri? SafeLink(object? value) =>
        value is string s && Uri.TryCreate(s.Trim(), UriKind.Absolute, out var uri) && LinkSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase) ? uri : null;

    /// <summary>A label (field, choice, type name) in the strings of the type.</summary>
    public string Label(AdminUserType type, string label)
    {
        ArgumentNullException.ThrowIfNull(type);
        return text.Text(label, type.Strings);
    }

    /// <summary>The value as text.</summary>
    public string Format(AdminUserType type, AdminUserField field, object? value)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(field);
        return (field.Kind, value) switch
        {
            (_, null) => Empty,
            (AdminUserFieldKind.Text or AdminUserFieldKind.MultilineText or AdminUserFieldKind.Phone or AdminUserFieldKind.Url, string s) => s,
            (AdminUserFieldKind.Boolean, bool b) => strings[b ? "UserValueYes" : "UserValueNo"],
            (AdminUserFieldKind.WholeNumber, long n) => n.ToString("N0", CultureInfo.CurrentCulture),
            (AdminUserFieldKind.DecimalNumber, decimal d) => d.ToString("G", CultureInfo.CurrentCulture),
            (AdminUserFieldKind.Date, DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            (AdminUserFieldKind.DateTime, DateTimeOffset t) => Time(t),
            (AdminUserFieldKind.Choice, string c) => field.Choices.FirstOrDefault(x => string.Equals(x.Value, c, StringComparison.Ordinal)) is { } choice ? Label(type, choice.Label) : c,
            _ => Mismatch(type, field, value),
        };
    }

    /// <summary>A time in UTC as the admin pages show it.</summary>
    public static string Time(DateTimeOffset? value) =>
        value is { } time ? time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) : Empty;

    private string Mismatch(AdminUserType type, AdminUserField field, object value)
    {
        if (_warned.TryAdd((type.Key, field.Key), true))
        {
            LogWrongType(logger, field.Key, type.Key, value.GetType().Name, field.Kind);
        }

        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? Empty;
    }

    [LoggerMessage(EventId = 125, Level = LogLevel.Warning, Message = "The field '{Field}' of the user type '{UserType}' has a value of type {ValueType}, which does not fit the kind {Kind}. It shows as text.")]
    private static partial void LogWrongType(ILogger logger, string field, string userType, string valueType, AdminUserFieldKind kind);
}
