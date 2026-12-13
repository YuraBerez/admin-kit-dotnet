using Microsoft.Extensions.Options;

namespace AdminKit;

/// <summary>
/// The time zone of the dashboard (<see cref="AdminDashboardOptions.TimeZone"/>), for a widget that
/// counts days, weeks or months. Inject it in a widget. It uses the <see cref="TimeProvider"/> of the
/// host, so a test can fix the time.
/// </summary>
/// <param name="options">The AdminKit options.</param>
/// <param name="time">The clock.</param>
public sealed class AdminDashboardTimeZone(IOptions<AdminKitOptions> options, TimeProvider time)
{
    /// <summary>The time zone.</summary>
    public TimeZoneInfo Zone { get; } = TryFind(options?.Value.Dashboard.TimeZone) ?? TimeZoneInfo.Utc;

    /// <summary>The current date in <see cref="Zone"/>.</summary>
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone).DateTime);

    /// <summary>The first instant of a date in <see cref="Zone"/>. A date whose midnight does not exist (a clock change) starts at the first valid time.</summary>
    /// <param name="date">The date.</param>
    /// <returns>The start of the date.</returns>
    public DateTimeOffset StartOfDay(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        while (Zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }

    /// <summary>The zone with the ID, or null when the system has none.</summary>
    internal static TimeZoneInfo? TryFind(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }
}
