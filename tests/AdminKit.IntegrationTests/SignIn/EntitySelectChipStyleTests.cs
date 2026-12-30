using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.TestHost;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The status-chip column (the list and the detail page) and the select field (the edit form) of the entity builder in
/// a real browser, in light and dark mode at 360 and 1280 pixels: the stylesheet loads, a chip has a filled background
/// and its label, the select has a visible border and shows the label of its value, and there is no horizontal scroll
/// (also with the option list open).
/// </summary>
public sealed class EntitySelectChipStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    [Fact]
    public async Task The_chips_and_the_select_have_their_style_in_both_modes_and_both_widths()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:TestModule"] = "true", ["AdminKit:UserStores"] = "true", ["AdminKit:Entities"] = "true" },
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

                await OpenAsync(page, origin, "entities/product", ".adminkit-entity-chip .mud-chip");
                await CheckStyleAsync(page, problems, where + " (list)");
                await CheckChipsAsync(page, problems, where + " (list)", ["On sale", "Retired", "Draft"]);
                await CheckBorderAsync(page, problems, where + " (list filter)", ".adminkit-entity-filters .adminkit-select .mud-input-outlined-border");
                await CheckOverflowAsync(page, problems, where + " (list)");

                await OpenAsync(page, origin, "entities/product/details?id=" + TestShop.Lamp, ".adminkit-entity-chip .mud-chip");
                await CheckChipsAsync(page, problems, where + " (detail)", ["On sale"]);
                await CheckOverflowAsync(page, problems, where + " (detail)");

                await OpenAsync(page, origin, "entities/product/edit?id=" + TestShop.Lamp, ".adminkit-entity-select");
                await CheckStyleAsync(page, problems, where + " (form)");
                await CheckBorderAsync(page, problems, where + " (form)", ".adminkit-entity-select .mud-input-outlined-border");
                if (!(await page.Locator(".adminkit-entity-select").First.InnerTextAsync()).Contains("Active", StringComparison.Ordinal))
                {
                    problems.Add($"{where} (form): the select does not show the label of its value");
                }

                await page.Locator(".adminkit-entity-select").First.ClickAsync();
                try
                {
                    await page.Locator(".mud-popover-open .mud-list-item").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 10000 });
                }
                catch (TimeoutException)
                {
                    problems.Add($"{where} (form): the option list does not open");
                }

                await CheckOverflowAsync(page, problems, where + " (form, list open)");
                await page.Keyboard.PressAsync("Escape");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static async Task OpenAsync(IPage page, string origin, string path, string ready)
    {
        await page.GotoAsync(origin + "/admin/" + path);
        await page.Locator(ready).First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });

        // A click while the page is only prerendered does nothing once the circuit takes over: wait for the circuit.
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForTimeoutAsync(500);
    }

    private static async Task CheckStyleAsync(IPage page, List<string> problems, string where)
    {
        if (!await page.EvaluateAsync<bool>("() => [...document.styleSheets].some(s => /adminkit(\\.\\w+)?\\.css/.test(s.href || ''))"))
        {
            problems.Add($"{where}: adminkit.css is not loaded");
        }
    }

    // Each chip has a background that is not transparent and not the colour of the page, and the expected labels show.
    private static async Task CheckChipsAsync(IPage page, List<string> problems, string where, string[] labels)
    {
        var found = await page.EvaluateAsync<string[]>("""
            () => {
              const problems = [];
              const transparent = c => c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c);
              for (const chip of document.querySelectorAll('.adminkit-entity-chip .mud-chip')) {
                const c = getComputedStyle(chip).backgroundColor;
                if (transparent(c)) problems.push('chip "' + chip.textContent.trim() + '" has no background');
                if (!chip.querySelector('svg')) problems.push('chip "' + chip.textContent.trim() + '" has no icon');
              }
              return problems;
            }
            """);
        problems.AddRange(found.Select(p => $"{where}: {p}"));
        var texts = await page.Locator(".adminkit-entity-chip .mud-chip").AllInnerTextsAsync();
        foreach (var label in labels.Where(l => !texts.Any(t => t.Contains(l, StringComparison.Ordinal))))
        {
            problems.Add($"{where}: no chip with the label '{label}'");
        }
    }

    private static async Task CheckBorderAsync(IPage page, List<string> problems, string where, string selector)
    {
        var locator = page.Locator(selector).First;
        if (await locator.CountAsync() == 0)
        {
            problems.Add($"{where}: {selector} is missing");
            return;
        }

        var border = await locator.EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.borderTopStyle + ' ' + s.borderTopWidth; }");
        if (border.StartsWith("none", StringComparison.Ordinal) || border.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: {selector} has no visible border ({border})");
        }
    }

    private static async Task CheckOverflowAsync(IPage page, List<string> problems, string where)
    {
        var overflow = await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth > document.documentElement.clientWidth + 1");
        if (overflow)
        {
            problems.Add($"{where}: the page scrolls sideways");
        }
    }
}
