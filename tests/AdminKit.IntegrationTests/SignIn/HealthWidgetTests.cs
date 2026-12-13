using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The health widget on the dashboard of a host that registers health checks, in a real browser: the page
/// shows before the slow check ends, each check has a status, a duration and a description, no exception text
/// shows, and the widget fits 360 and 1280 pixels. A host without health checks has no widget.
/// </summary>
public sealed class HealthWidgetTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string Probe = """
        () => {
          const widget = document.querySelector('[data-adminkit-widget="system.health"]');
          const box = widget ? widget.getBoundingClientRect() : null;
          const status = document.querySelector('[data-adminkit-health="database"] .adminkit-health-status');
          const s = status ? getComputedStyle(status) : null;
          return {
            overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
            cssLoaded: [...document.styleSheets].some(x => /adminkit(\.\w+)?\.css/.test(x.href || '')),
            inside: box ? box.left >= 0 && box.right <= window.innerWidth : false,
            statusBorder: s ? parseFloat(s.borderTopWidth) : -1,
          };
        }
        """;

    [Fact]
    public async Task The_widget_loads_after_the_page_shows_every_check_and_fits_both_widths()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:HealthChecks"] = "true" },
            kestrel: true);
        await using var browser = await OpenAsync(host);
        var page = browser.Page;
        await page.SetViewportSizeAsync(1280, 900);
        await page.GotoAsync(browser.Origin + "/admin/");

        // The page and the widget title show while the slow check runs.
        await page.Locator("[data-adminkit-widget='system.health'] .adminkit-state-loading").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
        await page.Locator("[data-adminkit-health='slow']").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });

        var text = await page.Locator("[data-adminkit-widget='system.health']").InnerTextAsync();
        Assert.Contains("System health", text, StringComparison.Ordinal);
        Assert.Contains("Connected", text, StringComparison.Ordinal);
        Assert.Contains("Slow answers", text, StringComparison.Ordinal);
        Assert.Contains("No answer", text, StringComparison.Ordinal);
        Assert.Contains("Unhealthy", text, StringComparison.Ordinal);
        Assert.Contains("Degraded", text, StringComparison.Ordinal);
        Assert.Contains("AdminKit ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret connection detail", await page.ContentAsync(), StringComparison.Ordinal);
        Assert.Equal(4, await page.Locator("[data-adminkit-widget='system.health'] .adminkit-health-entry").CountAsync());
        Assert.Matches(@"\d+ ms", text);

        foreach (var width in new[] { 360, 1280 })
        {
            await page.SetViewportSizeAsync(width, 900);
            await page.GotoAsync(browser.Origin + "/admin/");
            await page.Locator("[data-adminkit-health='slow']").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
            var probe = await page.EvaluateAsync<Metrics>(Probe);
            Assert.True(probe.CssLoaded, $"{width}px: adminkit.css is not loaded");
            Assert.True(probe.Overflow <= 0, $"{width}px: horizontal overflow of {probe.Overflow} px");
            Assert.True(probe.Inside, $"{width}px: the widget is outside the viewport");
            Assert.True(probe.StatusBorder > 0, $"{width}px: the status has no border");
        }
    }

    [Fact]
    public async Task A_host_without_health_checks_has_no_widget()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:NoHealthChecks"] = "true" },
            kestrel: true);
        await using var browser = await OpenAsync(host);

        await browser.Page.GotoAsync(browser.Origin + "/admin/");
        await browser.Page.Locator(".adminkit-version").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });

        Assert.Equal(0, await browser.Page.Locator("[data-adminkit-widget='system.health']").CountAsync());
    }

    private static async Task<SignedInBrowser> OpenAsync(SignInHost host)
    {
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        var address = host.Factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var origin = "http://localhost:" + new Uri(address).Port;
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await page.FillAsync("#adminkit-code", host.Code(secret));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");
        return new SignedInBrowser(playwright, browser, page, origin);
    }

    private sealed class SignedInBrowser(IPlaywright playwright, IBrowser browser, IPage page, string origin) : IAsyncDisposable
    {
        public IPage Page { get; } = page;

        public string Origin { get; } = origin;

        public async ValueTask DisposeAsync()
        {
            await browser.DisposeAsync();
            playwright.Dispose();
        }
    }

    private sealed class Metrics
    {
        public double Overflow { get; set; }

        public bool CssLoaded { get; set; }

        public bool Inside { get; set; }

        public double StatusBorder { get; set; }
    }
}
