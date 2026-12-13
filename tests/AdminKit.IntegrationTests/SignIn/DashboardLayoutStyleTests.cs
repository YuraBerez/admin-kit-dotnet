using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The edit mode of the dashboard layout in a real browser at 360 and 1280 pixels: the stylesheet
/// loads, the controls are visible and reachable with Tab, a move changes the order, and there is no
/// horizontal overflow (ADR-0017).
/// </summary>
public sealed class DashboardLayoutStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string Probe = """
        () => {
          const items = [...document.querySelectorAll('[data-adminkit-layout-item]')];
          const buttons = [...document.querySelectorAll('.adminkit-layout-item button')];
          const first = items[0];
          const fs = first ? getComputedStyle(first) : null;
          return {
            overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
            cssLoaded: [...document.styleSheets].some(x => /adminkit(\.\w+)?\.css/.test(x.href || '')),
            itemBorder: fs ? parseFloat(fs.borderTopWidth) : -1,
            buttonsVisible: buttons.length > 0 && buttons.every(b => { const r = b.getBoundingClientRect(); return r.width >= 24 && r.height >= 24 && r.right <= window.innerWidth && r.left >= 0; }),
            ids: items.map(i => i.getAttribute('data-adminkit-layout-item')),
          };
        }
        """;

    [Fact]
    public async Task The_edit_mode_fits_both_widths_is_reachable_with_the_keyboard_and_moves_a_widget()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:SampleModule"] = "true", ["AdminKit:TestModule"] = "true", ["AdminKit:UserStores"] = "true" },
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
        foreach (var width in new[] { 360, 1280 })
        {
            await page.SetViewportSizeAsync(width, 900);
            await page.GotoAsync(origin + "/admin/");
            // The widget loads after the circuit starts: a click before that is lost.
            await page.Locator(".adminkit-stat-tile").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
            await page.Locator(".adminkit-customize").ClickAsync();
            await page.Locator("[data-adminkit-layout-item]").First.WaitForAsync();
            var probe = await page.EvaluateAsync<Metrics>(Probe);
            var where = $"{width}px";

            Check(probe.CssLoaded, $"{where}: adminkit.css is not loaded", problems);
            Check(probe.Overflow <= 0, $"{where}: horizontal overflow of {probe.Overflow} px", problems);
            Check(probe.ItemBorder > 0, $"{where}: a list item has no border", problems);
            Check(probe.ButtonsVisible, $"{where}: a button is too small or outside the viewport", problems);
            Check(probe.Ids.Length >= 2, $"{where}: the edit list has fewer than two widgets", problems);

            // Tab reaches a layout button.
            await page.Locator(".adminkit-layout-help").ClickAsync();
            var reached = false;
            for (var i = 0; i < 30 && !reached; i++)
            {
                await page.Keyboard.PressAsync("Tab");
                reached = await page.EvaluateAsync<bool>("() => !!document.activeElement?.closest('.adminkit-layout-item')");
            }

            Check(reached, $"{where}: Tab does not reach the layout buttons", problems);

            // A move changes the DOM order.
            var before = probe.Ids;
            await page.Locator(".adminkit-layout-down").First.ClickAsync();
            var after = before;
            for (var i = 0; i < 50 && after.SequenceEqual(before); i++)
            {
                await Task.Delay(100);
                after = (await page.EvaluateAsync<Metrics>(Probe)).Ids;
            }

            Check(after[0] == before[1] && after[1] == before[0], $"{where}: Move down did not change the order", problems);
            await page.Locator(".adminkit-layout-cancel").ClickAsync();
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

    private sealed class Metrics
    {
        public double Overflow { get; set; }

        public bool CssLoaded { get; set; }

        public double ItemBorder { get; set; }

        public bool ButtonsVisible { get; set; }

        public string[] Ids { get; set; } = [];
    }
}
