using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The menu and the layout in a real browser, in light and dark mode at 360 and 1280 pixels: every menu
/// entry has an icon and the texts start at one place, the group titles share one style, the filter
/// narrows the menu, the menu has an accessible name and the skip link is the first stop of the Tab key,
/// the drawer is closed on a phone and closes after a click on an entry, the 404 page has a way back
/// to the dashboard, and there is no horizontal overflow.
/// </summary>
public sealed class ShellNavigationStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string Overflow = "() => document.documentElement.scrollWidth - document.documentElement.clientWidth";

    private const string Links = "() => [...document.querySelectorAll('.adminkit-nav a.mud-nav-link')].map(a => ({ name: a.textContent.trim(), icon: !!a.querySelector('.mud-nav-link-icon'), x: Math.round(a.querySelector('.mud-nav-link-text').getBoundingClientRect().left) }))";

    private const string Titles = "() => [...document.querySelectorAll('.adminkit-nav-group-title')].map(t => { const s = getComputedStyle(t); return s.fontSize + '|' + s.fontWeight + '|' + s.textTransform + '|' + s.color; })";

    [Fact]
    public async Task The_menu_and_the_layout_work_in_both_modes_and_both_widths()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            options: new Dictionary<string, string> { ["PrimaryColor"] = "#0F766E" },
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
                await OpenAsync(page, origin + "/admin/");
                var phone = width < 600;
                if (phone)
                {
                    if (await page.Locator(".adminkit-drawer.mud-drawer--open").CountAsync() != 0)
                    {
                        problems.Add($"{where}: the drawer is open on first load");
                    }

                    await page.ClickAsync(".adminkit-menu-toggle");
                    await page.Locator(".adminkit-drawer.mud-drawer--open").WaitForAsync();
                    await page.WaitForTimeoutAsync(400);
                }

                await CheckMenuAsync(page, problems, where, phone);
                await CheckOverflowAsync(page, problems, where);
                if (phone)
                {
                    await page.Locator(".adminkit-nav a.mud-nav-link", new PageLocatorOptions { HasText = "UI kit" }).ClickAsync();
                    await page.WaitForURLAsync("**/admin/sample/ui-kit");
                    await page.Locator(".adminkit-drawer.mud-drawer--open").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
                }

                await OpenAsync(page, origin + "/admin/no-such-page");
                if (await page.Locator("main .adminkit-button >> text=Go to the dashboard").CountAsync() != 1)
                {
                    problems.Add($"{where}: the 404 page has no way back to the dashboard");
                }

                await CheckOverflowAsync(page, problems, $"{where} 404");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static async Task OpenAsync(IPage page, string url)
    {
        await page.GotoAsync(url);
        Assert.True(await page.EvaluateAsync<bool>("() => [...document.styleSheets].some(s => /adminkit(\\.\\w+)?\\.css/.test(s.href || ''))"), "adminkit.css is not loaded");
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForTimeoutAsync(500);
    }

    private static async Task CheckMenuAsync(IPage page, List<string> problems, string where, bool phone)
    {
        var links = await page.EvaluateAsync<NavLink[]>(Links);
        if (links.Length < 3)
        {
            problems.Add($"{where}: only {links.Length} menu entries");
        }

        foreach (var link in links.Where(l => !l.Icon))
        {
            problems.Add($"{where}: \"{link.Name}\" has no icon");
        }

        if (links.Select(l => l.X).Distinct().Count() > 1)
        {
            problems.Add($"{where}: the menu texts start at different places: {string.Join(", ", links.Select(l => $"{l.Name}={l.X}"))}");
        }

        var titles = await page.EvaluateAsync<string[]>(Titles);
        if (titles.Length == 0 || titles.Distinct().Count() > 1)
        {
            problems.Add($"{where}: group titles are not one style: {string.Join(" ; ", titles.Distinct())}");
        }

        if (string.IsNullOrWhiteSpace(await page.Locator(".adminkit-nav").GetAttributeAsync("aria-label")))
        {
            problems.Add($"{where}: the menu has no accessible name");
        }

        // The filter narrows the menu and the empty state shows.
        var filter = page.Locator(".adminkit-nav-filter input");
        await filter.FillAsync("UI kit");
        await page.WaitForFunctionAsync("() => document.querySelectorAll('.adminkit-nav a.mud-nav-link').length === 1");
        await filter.FillAsync("zzzz-no-entry");
        await page.Locator(".adminkit-nav-empty").WaitForAsync();
        await filter.FillAsync(string.Empty);
        await page.WaitForFunctionAsync("(n) => document.querySelectorAll('.adminkit-nav a.mud-nav-link').length === n", links.Length);

        if (!phone)
        {
            await page.EvaluateAsync("() => document.activeElement?.blur()");
            if (await page.EvaluateAsync<bool>("() => document.activeElement?.closest('.adminkit-nav-filter') != null"))
            {
                problems.Add($"{where}: the filter still has focus before Ctrl+K");
            }

            await page.Keyboard.PressAsync("Control+k");
            if (!await page.EvaluateAsync<bool>("() => document.activeElement?.closest('.adminkit-nav-filter') !== null"))
            {
                problems.Add($"{where}: Ctrl+K does not focus the filter");
            }

            await OpenAsync(page, page.Url);
            await page.Keyboard.PressAsync("Tab");
            if (!await page.EvaluateAsync<bool>("() => document.activeElement?.classList.contains('adminkit-skip-link') === true"))
            {
                problems.Add($"{where}: the skip link is not the first stop of the Tab key");
            }

            // On a page that is not the dashboard the skip link must stay on the page (<base href>).
            await OpenAsync(page, page.Url.Replace("/admin/", "/admin/sample/ui-kit"));
            var before = page.Url;
            await page.Keyboard.PressAsync("Tab");
            await page.Keyboard.PressAsync("Enter");
            if (page.Url != before || !await page.EvaluateAsync<bool>("() => document.activeElement?.id === 'adminkit-main'"))
            {
                problems.Add($"{where}: the skip link does not move focus to the main area ({page.Url})");
            }
        }
    }

    private static async Task CheckOverflowAsync(IPage page, List<string> problems, string where)
    {
        var overflow = await page.EvaluateAsync<int>(Overflow);
        if (overflow > 0)
        {
            problems.Add($"{where}: horizontal overflow of {overflow} px");
        }
    }

    private sealed class NavLink
    {
        public string Name { get; set; } = string.Empty;

        public bool Icon { get; set; }

        public int X { get; set; }
    }
}
