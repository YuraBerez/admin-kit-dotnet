using System.Globalization;
using AdminKit.Components;
using AdminKit.Tests.Shell;

namespace AdminKit.Tests.Components;

public sealed class AdminTrendChartTests : ShellTestContext
{
    private static readonly AdminTrendPoint[] Points =
    [
        new(new DateOnly(2026, 12, 1), 4),
        new(new DateOnly(2026, 12, 2), 9),
        new(new DateOnly(2026, 12, 3), 6),
    ];

    [Fact]
    public void The_chart_is_an_SVG_with_a_text_alternative_and_a_caption()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            var chart = Render<AdminTrendChart>(p => p.Add(x => x.Points, Points).Add(x => x.Label, "New users per day").Add(x => x.Height, 100));

            var svg = chart.Find("svg[role=img]");
            Assert.Equal("New users per day: from 12/1/2026 to 12/3/2026, lowest 4, highest 9", svg.GetAttribute("aria-label"));
            Assert.Equal("0 0 600 100", svg.GetAttribute("viewBox"));
            Assert.Equal("height: 100px", svg.GetAttribute("style"));
            Assert.Equal("0,94 300,6 600,58.8", chart.Find("polyline").GetAttribute("points"));
            Assert.Equal(["12/1/2026", "Lowest 4, highest 9", "12/3/2026"], chart.FindAll("figcaption span").Select(s => s.TextContent));
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }

    [Fact]
    public void Without_points_the_chart_shows_the_empty_text()
    {
        var chart = Render<AdminTrendChart>(p => p.Add(x => x.Points, []).Add(x => x.Label, "New users"));

        Assert.Empty(chart.FindAll("svg"));
        Assert.Equal("Nothing to show yet.", chart.Find(".adminkit-trend-empty p").TextContent);
    }

    [Fact]
    public void A_single_point_draws_a_line_in_the_middle()
    {
        var chart = Render<AdminTrendChart>(p => p.Add(x => x.Points, [Points[0]]).Add(x => x.Label, "One"));

        Assert.Equal("300,80", chart.Find("polyline").GetAttribute("points"));
    }
}
