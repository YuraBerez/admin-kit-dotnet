using System.Globalization;
using AdminKit.Components;
using AdminKit.Tests.Shell;

namespace AdminKit.Tests.Components;

public sealed class AdminStatTileTests : ShellTestContext
{
    private IRenderedComponent<AdminStatTile> Tile(decimal? value, decimal? previous, string? format = null, IReadOnlyList<decimal>? trend = null, string? period = null) =>
        Render<AdminStatTile>(p => p
            .Add(x => x.Label, "New users")
            .Add(x => x.Value, value)
            .Add(x => x.Previous, previous)
            .Add(x => x.Format, format)
            .Add(x => x.Trend, trend)
            .Add(x => x.PeriodLabel, period));

    [Fact]
    public void An_increase_shows_the_up_arrow_the_percent_and_the_period()
    {
        var tile = Tile(120, 100, period: "vs last week");

        Assert.Equal("New users", tile.Find(".adminkit-stat-label").TextContent);
        Assert.Equal("120", tile.Find(".adminkit-stat-value").TextContent);
        Assert.NotNull(tile.Find(".adminkit-stat-delta-up"));
        Assert.Equal("▲", tile.Find(".adminkit-stat-arrow").TextContent);
        Assert.Equal("20%", tile.Find(".adminkit-stat-delta > span[aria-hidden]:not(.adminkit-stat-arrow)").TextContent);
        Assert.Equal("Up 20%", tile.Find(".adminkit-sr-only").TextContent);
        Assert.Equal("vs last week", tile.Find(".adminkit-stat-period").TextContent);
    }

    [Fact]
    public void A_decrease_shows_the_down_arrow_and_the_size_of_the_drop()
    {
        var tile = Tile(75, 100);

        Assert.Equal("▼", tile.Find(".adminkit-stat-arrow").TextContent);
        Assert.NotNull(tile.Find(".adminkit-stat-delta-down"));
        Assert.Equal("Down 25%", tile.Find(".adminkit-sr-only").TextContent);
    }

    [Fact]
    public void No_change_shows_no_arrow()
    {
        var tile = Tile(50, 50);

        Assert.NotNull(tile.Find(".adminkit-stat-delta-flat"));
        Assert.Empty(tile.FindAll(".adminkit-stat-arrow"));
        Assert.Equal("No change", tile.Find(".adminkit-sr-only").TextContent);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(5, null)]
    [InlineData(null, 10)]
    public void Without_a_value_to_compare_with_a_dash_shows_instead_of_a_change(int? value, int? previous)
    {
        var tile = Tile(value, previous);

        Assert.NotNull(tile.Find(".adminkit-stat-delta-none"));
        Assert.Equal("—", tile.Find(".adminkit-stat-delta-none [aria-hidden]").TextContent);
        Assert.Empty(tile.FindAll(".adminkit-stat-arrow"));
        Assert.Equal("No value to compare with", tile.Find(".adminkit-sr-only").TextContent);
    }

    [Fact]
    public void A_missing_value_shows_a_dash_and_the_format_and_culture_shape_the_number()
    {
        Assert.Equal("—", Tile(null, null).Find(".adminkit-stat-value").TextContent);

        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("1.234,5", Tile(1234.5m, 1000, "#,##0.0").Find(".adminkit-stat-value").TextContent);
            Assert.Equal("23,4%", Tile(1234, 1000).Find(".adminkit-stat-delta > span[aria-hidden]:not(.adminkit-stat-arrow)").TextContent);
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }

    [Fact]
    public void A_negative_earlier_value_does_not_flip_the_direction()
    {
        // From -10 to 10 is an increase.
        Assert.NotNull(Tile(10, -10).Find(".adminkit-stat-delta-up"));
    }

    [Fact]
    public void The_sparkline_shows_with_two_values_and_is_hidden_from_assistive_technology()
    {
        Assert.Empty(Tile(1, 1, trend: [3m]).FindAll("svg"));
        Assert.Empty(Tile(1, 1).FindAll("svg"));

        var svg = Tile(1, 1, trend: [1m, 3m, 2m]).Find("svg.adminkit-stat-spark");
        Assert.Equal("true", svg.GetAttribute("aria-hidden"));
        Assert.Equal("0,30 50,2 100,16", svg.QuerySelector("polyline")!.GetAttribute("points"));
    }
}
