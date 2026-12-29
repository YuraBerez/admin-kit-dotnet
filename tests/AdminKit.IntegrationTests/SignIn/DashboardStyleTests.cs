using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The dashboard with the stat tile and the trend chart of the sample module in a real browser, in
/// light and dark mode at 360 and 1280 pixels: the stylesheet loads, the tile has a border, the chart
/// and the sparkline are drawn inside the page, and there is no horizontal overflow.
/// </summary>
public sealed class DashboardStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string Probe = """
        () => {
          const box = el => { const r = el.getBoundingClientRect(); return { left: r.left, right: r.right, width: r.width, height: r.height }; };
          const tile = document.querySelector('.adminkit-stat-tile');
          const chart = document.querySelector('.adminkit-trend-svg');
          const spark = document.querySelector('.adminkit-stat-spark');
          const title = document.querySelector('.adminkit-widget-title');
          const s = tile ? getComputedStyle(tile) : null;
          return {
            overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
            cssLoaded: [...document.styleSheets].some(x => /adminkit(\.\w+)?\.css/.test(x.href || '')),
            tileBorder: s ? parseFloat(s.borderTopWidth) : -1,
            tileFill: s ? s.backgroundColor : '',
            tile: tile ? box(tile) : null,
            chart: chart ? box(chart) : null,
            chartHasLine: !!document.querySelector('.adminkit-trend-line'),
            spark: spark ? box(spark) : null,
            viewport: window.innerWidth,
            value: document.querySelector('.adminkit-stat-value')?.textContent ?? '',
            titleMarginTop: title ? parseFloat(getComputedStyle(title).marginTop) : -1,
          };
        }
        """;

    [Fact]
    public async Task The_dashboard_tiles_and_chart_fit_both_widths_in_both_modes()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:SampleModule"] = "true", ["AdminKit:UserStores"] = "true" },
            kestrel: true);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        var address = host.Factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var origin = "http://localhost:" + new Uri(address).Port;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();

        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await page.FillAsync("#adminkit-code", host.Code(secret));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");

        var problems = new List<string>();
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = scheme, ReducedMotion = ReducedMotion.Reduce });
            foreach (var width in new[] { 360, 1280 })
            {
                var where = $"{scheme} {width}px";
                await page.SetViewportSizeAsync(width, 900);
                await page.GotoAsync(origin + "/admin/");

                // The widget loads after the first render: wait for the tile.
                await page.Locator(".adminkit-stat-tile").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
                await page.Locator(".adminkit-trend-line").First.WaitForAsync();
                var probe = await page.EvaluateAsync<Metrics>(Probe);

                Check(probe.CssLoaded, $"{where}: adminkit.css is not loaded", problems);
                Check(probe.Overflow <= 0, $"{where}: horizontal overflow of {probe.Overflow} px", problems);
                Check(probe.TileBorder > 0 || (probe.TileFill != "rgba(0, 0, 0, 0)" && probe.TileFill != "transparent"), $"{where}: the tile has no border and no fill", problems);
                Check(probe.Tile is { Width: > 100 } tile && tile.Left >= 0 && tile.Right <= probe.Viewport, $"{where}: the tile is outside the viewport", problems);
                Check(probe.Chart is { Width: > 100, Height: > 50 } chart && chart.Left >= 0 && chart.Right <= probe.Viewport, $"{where}: the chart is not drawn inside the viewport", problems);
                Check(probe.ChartHasLine, $"{where}: the chart has no line", problems);
                Check(probe.Spark is { Width: > 50, Height: > 10 }, $"{where}: the sparkline is not drawn", problems);
                Check(probe.TitleMarginTop == 0, $"{where}: the widget title has a top margin of {probe.TitleMarginTop} px (a page heading rule wins over the widget rule)", problems);
                Check(probe.Value.Length > 0 && probe.Value != "—", $"{where}: the tile shows no number: '{probe.Value}'", problems);
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static void Check(bool ok, string message, List<string> problems)
    {
        if (!ok)
        {
            problems.Add(message);
        }
    }

    private sealed class Box
    {
        public double Left { get; set; }

        public double Right { get; set; }

        public double Width { get; set; }

        public double Height { get; set; }
    }

    private sealed class Metrics
    {
        public double Overflow { get; set; }

        public bool CssLoaded { get; set; }

        public double TileBorder { get; set; }

        public string TileFill { get; set; } = string.Empty;

        public Box? Tile { get; set; }

        public Box? Chart { get; set; }

        public bool ChartHasLine { get; set; }

        public Box? Spark { get; set; }

        public double Viewport { get; set; }

        public string Value { get; set; } = string.Empty;

        public double TitleMarginTop { get; set; }
    }
}
