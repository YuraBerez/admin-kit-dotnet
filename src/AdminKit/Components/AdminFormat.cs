using System.Globalization;

namespace AdminKit.Components;

/// <summary>
/// One rule for dates, numbers and sizes in the admin. Dates show as <c>yyyy-MM-dd HH:mm</c> in the time
/// zone of <see cref="AdminKitOptions.Dashboard"/> (UTC by default), the same zone for all admins. Numbers
/// and sizes use the culture of the circuit (<see cref="CultureInfo.CurrentCulture"/>), which the host
/// sets with request localization. Inject it in a page to format dates (the number and size methods are static); do not format dates by hand.
/// </summary>
public sealed class AdminFormat
{
    private static readonly string[] ByteUnits = ["B", "KB", "MB", "GB", "TB", "PB"];

    private readonly AdminDashboardTimeZone _zone;

    internal AdminFormat(AdminDashboardTimeZone zone) => _zone = zone;

    /// <summary>The date of a moment in the admin time zone, as <c>yyyy-MM-dd</c>.</summary>
    /// <param name="value">The moment.</param>
    /// <returns>The text.</returns>
    public string Date(DateTimeOffset value) => Local(value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The date and time of a moment in the admin time zone, as <c>yyyy-MM-dd HH:mm</c>.</summary>
    /// <param name="value">The moment.</param>
    /// <returns>The text.</returns>
    public string DateTime(DateTimeOffset value) => Local(value).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The UTC offset of the admin time zone at a moment, for a tooltip, for example <c>UTC+02:00</c>.</summary>
    /// <param name="value">The moment.</param>
    /// <returns>The text.</returns>
    public string Offset(DateTimeOffset value)
    {
        var offset = _zone.Zone.GetUtcOffset(value);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        return "UTC" + sign + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>A whole number in the culture of the admin, with the group separator.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text.</returns>
    public static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>A number with a fraction in the culture of the admin.</summary>
    /// <param name="value">The number.</param>
    /// <param name="decimals">The digits after the separator, 0 to 6.</param>
    /// <returns>The text.</returns>
    public static string Number(decimal value, int decimals)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 6);
        return value.ToString("N" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);
    }

    /// <summary>A size in bytes with one unit rule: units of 1,024, one decimal above a kilobyte, for example <c>1.5 MB</c>.</summary>
    /// <param name="bytes">The size. A negative size shows as 0 B.</param>
    /// <returns>The text.</returns>
    public static string Bytes(long bytes)
    {
        var size = (double)Math.Max(bytes, 0);
        var unit = 0;
        while (size >= 1024 && unit < ByteUnits.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        var text = unit == 0 ? ((long)size).ToString("N0", CultureInfo.CurrentCulture) : size.ToString("N1", CultureInfo.CurrentCulture);
        return text + " " + ByteUnits[unit];
    }

    private System.DateTime Local(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, _zone.Zone).DateTime;
}
