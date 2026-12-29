using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The data kit (table, pager, status chip, id, search) on the sample page in a real browser, in light and
/// dark mode at 360 and 1280 pixels: the stylesheet loads, the search box and the pager buttons have a visible
/// border, there is no horizontal scroll, card mode starts at 360 px and keeps table semantics in the accessibility
/// tree, a sort header works by keyboard and sets aria-sort, and a slow load keeps the rows with aria-busy.
/// </summary>
public sealed class ShellDataKitStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    [Fact]
    public async Task The_data_kit_is_usable_in_both_modes_and_both_widths()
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
                await OpenAsync(page, origin);
                await CheckStyleAsync(page, problems, where);
                await CheckLayoutAsync(page, problems, where, width);
                await CheckSortAsync(page, problems, where);
                await CheckSlowLoadAsync(page, problems, where);
                await CheckOverflowAsync(page, problems, where);
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private const string Orders = "[data-sample=orders]";

    private static async Task OpenAsync(IPage page, string origin)
    {
        await page.GotoAsync(origin + "/admin/sample/ui-kit");
        await page.Locator(Orders + " tbody tr").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });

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

        var search = await page.Locator(Orders + " .adminkit-datatable-search .mud-input-outlined-border").First.EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.borderTopStyle + ' ' + s.borderTopWidth; }");
        if (search.StartsWith("none", StringComparison.Ordinal) || search.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the search box has no visible border ({search})");
        }

        var next = await page.Locator(Orders + " .adminkit-pager-next").EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.borderTopStyle + ' ' + s.borderTopWidth; }");
        if (next.StartsWith("none", StringComparison.Ordinal) || next.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the pager button has no visible border ({next})");
        }

        // One table look: a header on the surface in the text colour, token padding; the compact activity table is denser.
        var look = await page.Locator(Orders + " thead th").First.EvaluateAsync<string>("el => { const s = getComputedStyle(el); const p = getComputedStyle(el.closest('table').closest('.adminkit-datatable-box')); return (s.backgroundColor === p.backgroundColor ? 'surface' : 'other') + ' ' + parseFloat(s.fontWeight) + ' ' + s.textTransform; }");
        if (look != "surface 600 none")
        {
            problems.Add($"{where}: the table header is not the unified look ({look})");
        }

        var padding = await page.Locator(Orders + " tbody td").First.EvaluateAsync<double>("el => parseFloat(getComputedStyle(el).paddingTop)");
        var compact = await page.Locator("[data-sample=activity] tbody td").First.EvaluateAsync<double>("el => parseFloat(getComputedStyle(el).paddingTop)");
        // The card layout under 480 px sets its own padding, so only the table layout shows the density.
        if (!where.Contains("360px", StringComparison.Ordinal) && (compact >= padding || padding <= 0))
        {
            problems.Add($"{where}: the compact table is not denser ({compact}px against {padding}px)");
        }

        var sticky = await page.Locator("[data-sample=activity] thead th").First.EvaluateAsync<string>("el => getComputedStyle(el).position");
        if (sticky != "sticky")
        {
            problems.Add($"{where}: the sticky header is {sticky}");
        }

        var chip = await page.Locator(Orders + " .adminkit-status-chip").First.EvaluateAsync<string>("el => el.querySelector('svg') ? el.textContent.trim() : ''");
        if (string.IsNullOrEmpty(chip))
        {
            problems.Add($"{where}: the status chip has no icon or no text");
        }
    }

    private static async Task CheckLayoutAsync(IPage page, List<string> problems, string where, int width)
    {
        var display = await page.Locator(Orders + " tbody td").First.EvaluateAsync<string>("el => getComputedStyle(el).display");
        var card = width < 480 + 100;
        if (card != (display == "flex"))
        {
            problems.Add($"{where}: card mode is {(card ? "off" : "on")} (cell display {display})");
        }

        var lowShown = await page.Locator(Orders + " th.adminkit-col-low").First.EvaluateAsync<bool>("el => el.getClientRects().length > 0 || el.closest('thead') !== null && getComputedStyle(el.closest('thead')).position === 'absolute'");
        if (!card && !lowShown)
        {
            problems.Add($"{where}: a low-priority column is hidden at a wide size");
        }

        var snapshot = await page.Locator(Orders + " table").AriaSnapshotAsync();
        foreach (var expected in new[] { "table", "columnheader \"Order", "columnheader \"Customer", "rowheader \"ORD-0001", "cell" })
        {
            if (!snapshot.Contains(expected, StringComparison.Ordinal))
            {
                problems.Add($"{where}: the accessibility tree has no '{expected}':{Environment.NewLine}{snapshot[..Math.Min(snapshot.Length, 1500)]}");
            }
        }

        var rows = await page.Locator(Orders + " tbody tr").CountAsync();
        if (rows != 25)
        {
            problems.Add($"{where}: the table has {rows} rows, expected 25");
        }

        var range = await page.Locator(Orders + " .adminkit-pager-range").TextContentAsync();
        if (range?.Trim() != "1-25 of 120")
        {
            problems.Add($"{where}: the pager says '{range}'");
        }
    }

    private static async Task CheckSortAsync(IPage page, List<string> problems, string where)
    {
        await page.Locator(Orders + " thead .adminkit-sort").First.FocusAsync();
        var ring = await page.Locator(Orders + " thead .adminkit-sort").First.EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.outlineStyle + ' ' + s.outlineWidth; }");
        if (ring.StartsWith("none", StringComparison.Ordinal) || ring.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the focused sort header has no focus ring ({ring})");
        }

        await page.Keyboard.PressAsync("Enter");
        await page.Locator(Orders + " thead th[aria-sort=ascending]").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await page.Keyboard.PressAsync("Enter");
        await page.Locator(Orders + " thead th[aria-sort=descending]").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        var first = await page.Locator(Orders + " tbody tr").First.Locator("th, td").First.TextContentAsync();
        if (first is null || !first.Contains("ORD-0120", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the descending sort starts with '{first}'");
        }

        await page.Keyboard.PressAsync("Enter");
        await page.WaitForFunctionAsync("() => document.querySelector('[data-sample=orders] thead th').getAttribute('aria-sort') === 'none'", null, new PageWaitForFunctionOptions { Timeout = 5000 });
    }

    private static async Task CheckSlowLoadAsync(IPage page, List<string> problems, string where)
    {
        var search = page.Locator(Orders + " .adminkit-datatable-search input");
        await search.FillAsync("slow");
        await page.Locator(Orders + " .adminkit-datatable-box[aria-busy=true]").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        var rows = await page.Locator(Orders + " tbody tr").CountAsync();
        if (rows == 0)
        {
            problems.Add($"{where}: the rows went away during a slow load");
        }

        await page.Locator(Orders + " .adminkit-datatable-box[aria-busy=false]").WaitForAsync(new LocatorWaitForOptions { Timeout = 10000 });
        await search.FillAsync(string.Empty);
        await page.Locator(Orders + " .adminkit-pager-range:has-text('of 120')").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
    }

    private static async Task CheckOverflowAsync(IPage page, List<string> problems, string where)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        if (overflow > 0)
        {
            problems.Add($"{where}: horizontal overflow of {overflow} px");
        }
    }
}
