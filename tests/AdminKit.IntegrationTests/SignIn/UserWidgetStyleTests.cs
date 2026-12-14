using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The built-in user widgets in a real browser, in light and dark mode at 360 and 1280 pixels: the
/// stylesheet loads, every widget and its tiles are drawn inside the page with a border or a fill,
/// the chart and the list of the latest users are visible, and there is no horizontal overflow.
/// </summary>
public sealed class UserWidgetStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private static readonly string[] Kinds = ["new", "active", "blocked", "unconfirmed", "latest"];

    private const string Probe = """
        (kinds) => {
          const box = el => { const r = el.getBoundingClientRect(); return { left: r.left, right: r.right, width: r.width, height: r.height }; };
          const widgets = kinds.map(k => {
            const w = document.querySelector(`[data-adminkit-widget="users.customer.${k}"]`);
            const tile = w?.querySelector('.adminkit-stat-tile');
            const s = tile ? getComputedStyle(tile) : null;
            return {
              kind: k,
              box: w ? box(w) : null,
              tiles: w ? w.querySelectorAll('.adminkit-stat-tile').length : 0,
              tileBorder: s ? parseFloat(s.borderTopWidth) : -1,
              tileFill: s ? s.backgroundColor : '',
              links: w ? w.querySelectorAll('.adminkit-user-latest a').length : 0,
              chart: w?.querySelector('.adminkit-trend-svg') ? box(w.querySelector('.adminkit-trend-svg')) : null,
              note: w?.querySelector('.adminkit-stat-note')?.textContent ?? '',
            };
          });
          return {
            overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
            cssLoaded: [...document.styleSheets].some(x => /adminkit(\.\w+)?\.css/.test(x.href || '')),
            viewport: window.innerWidth,
            widgets,
          };
        }
        """;

    [Fact]
    public async Task The_user_widgets_fit_both_widths_in_both_modes()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:UserStores"] = "true" },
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

                // The widgets load after the first render: wait for the last one and the chart.
                await page.Locator("[data-adminkit-widget='users.customer.latest'] .adminkit-user-latest a").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
                await page.Locator("[data-adminkit-widget='users.customer.new'] .adminkit-trend-svg").WaitForAsync();
                await page.Locator("[data-adminkit-widget='users.customer.blocked'] .adminkit-stat-tile").WaitForAsync();
                var probe = await page.EvaluateAsync<Metrics>(Probe, Kinds);

                Check(probe.CssLoaded, $"{where}: adminkit.css is not loaded", problems);
                Check(probe.Overflow <= 0, $"{where}: horizontal overflow of {probe.Overflow} px", problems);
                foreach (var widget in probe.Widgets)
                {
                    var name = $"{where}: widget {widget.Kind}";
                    Check(widget.Box is { Width: > 100, Height: > 40 } b && b.Left >= 0 && b.Right <= probe.Viewport, $"{name} is not inside the viewport", problems);
                    if (widget.Kind != "latest")
                    {
                        Check(widget.Tiles > 0, $"{name} has no tile", problems);
                        Check(widget.TileBorder > 0 || (widget.TileFill != "rgba(0, 0, 0, 0)" && widget.TileFill != "transparent"), $"{name}: the tile has no border and no fill", problems);
                    }
                }

                Check(probe.Widgets.First(w => w.Kind == "new").Chart is { Width: > 100, Height: > 50 }, $"{where}: the chart is not drawn", problems);
                Check(probe.Widgets.First(w => w.Kind == "active").Note.Contains("no history", StringComparison.Ordinal), $"{where}: the snapshot note is missing", problems);
                Check(probe.Widgets.First(w => w.Kind == "latest").Links == 2, $"{where}: the latest users are not linked", problems);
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

    private sealed class WidgetMetrics
    {
        public string Kind { get; set; } = string.Empty;

        public Box? Box { get; set; }

        public int Tiles { get; set; }

        public double TileBorder { get; set; }

        public string TileFill { get; set; } = string.Empty;

        public int Links { get; set; }

        public Box? Chart { get; set; }

        public string Note { get; set; } = string.Empty;
    }

    private sealed class Metrics
    {
        public double Overflow { get; set; }

        public bool CssLoaded { get; set; }

        public double Viewport { get; set; }

        public List<WidgetMetrics> Widgets { get; set; } = [];
    }
}
