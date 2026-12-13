using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Widgets;

public sealed class AdminDashboardTimeZoneTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static AdminDashboardTimeZone Create(string zone, DateTimeOffset now)
    {
        var options = new AdminKitOptions { TotpIssuer = "Example Admin" };
        options.Dashboard.TimeZone = zone;
        return new AdminDashboardTimeZone(Options.Create(options), new FixedTime(now));
    }

    [Fact]
    public void The_default_is_UTC()
    {
        var zone = new AdminDashboardTimeZone(Options.Create(new AdminKitOptions { TotpIssuer = "Example Admin" }), new FixedTime(new DateTimeOffset(2026, 12, 13, 23, 30, 0, TimeSpan.Zero)));

        Assert.Equal(TimeZoneInfo.Utc, zone.Zone);
        Assert.Equal(new DateOnly(2026, 12, 13), zone.Today);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero), zone.StartOfDay(zone.Today));
    }

    [Fact]
    public void Today_and_the_start_of_a_day_follow_the_zone()
    {
        // 23:30 UTC is already the next day at UTC+2.
        var zone = Create("Etc/GMT-2", new DateTimeOffset(2026, 12, 13, 23, 30, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 12, 14), zone.Today);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.FromHours(2)), zone.StartOfDay(zone.Today));
    }

    [Fact]
    public void A_day_whose_midnight_does_not_exist_starts_at_the_first_valid_time()
    {
        // Brazil gave up summer time in 2019; use a zone that skips midnight: America/Havana (clocks go 00:00 to 01:00).
        var havana = TimeZoneInfo.FindSystemTimeZoneById("America/Havana");
        var day = new DateOnly(2026, 3, 8);
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        if (!havana.IsInvalidTime(midnight))
        {
            return;
        }

        var start = Create("America/Havana", new DateTimeOffset(2026, 3, 8, 12, 0, 0, TimeSpan.Zero)).StartOfDay(day);

        Assert.Equal(1, start.Hour);
    }
}
