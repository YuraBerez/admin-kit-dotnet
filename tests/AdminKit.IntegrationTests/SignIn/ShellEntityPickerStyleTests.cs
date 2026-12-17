using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The entity form editors in a real browser, in light and dark mode at 360 and 1280 pixels: the stylesheet loads,
/// the picker and the date and time inputs have a visible border, there is no horizontal scroll (also with the list
/// open), the picker works by keyboard, a link click on a changed form asks before it leaves, and the browser asks
/// before the tab closes (Blazor registers beforeunload while the form has changes).
/// </summary>
public sealed class ShellEntityPickerStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    [Fact]
    public async Task The_form_editors_are_usable_in_both_modes_and_both_widths_and_the_guard_asks()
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
                await OpenAsync(page, origin, "entities/ledger_entry/edit?id=1", ".adminkit-entity-datetime");
                await CheckBorderAsync(page, problems, where, ".adminkit-entity-datetime .mud-input-outlined-border");
                await CheckOverflowAsync(page, problems, where + " (date and time)");
                await OpenAsync(page, origin, "entities/ledger_line/edit?id=1", ".adminkit-picker-input");
                await CheckStyleAsync(page, problems, where);
                await CheckBorderAsync(page, problems, where, ".adminkit-picker-box");
                await CheckKeyboardAsync(page, problems, where);
                await CheckOverflowAsync(page, problems, where + " (picker list open)");
            }
        }

        await CheckGuardAsync(page, origin, problems);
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

    private static async Task CheckBorderAsync(IPage page, List<string> problems, string where, string selector)
    {
        var border = await page.Locator(selector).First.EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.borderTopStyle + ' ' + s.borderTopWidth; }");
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

    private static async Task CheckKeyboardAsync(IPage page, List<string> problems, string where)
    {
        var input = page.Locator(".adminkit-picker-input");
        await input.FocusAsync();
        await page.Locator("ul[role=listbox] li[role=option]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 10000 });
        if (await input.GetAttributeAsync("aria-expanded") != "true")
        {
            problems.Add($"{where}: the list does not open on focus");
        }

        var before = await input.InputValueAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("ArrowDown");

        // Each key is a round trip to the circuit.
        try
        {
            await page.WaitForFunctionAsync("() => !!document.querySelector('.adminkit-picker-input').getAttribute('aria-activedescendant')", null, new PageWaitForFunctionOptions { Timeout = 10000 });
        }
        catch (TimeoutException)
        {
            problems.Add($"{where}: ArrowDown sets no active option");
        }

        await CheckOverflowAsync(page, problems, where + " (list open)");
        await CheckActiveVisibleAsync(page, problems, where);
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForFunctionAsync("(before) => document.querySelector('.adminkit-picker-input').value !== before", before, new PageWaitForFunctionOptions { Timeout = 10000 });
        if (await page.Locator("ul[role=listbox]").CountAsync() != 0)
        {
            problems.Add($"{where}: the list stays open after Enter");
        }
    }

    // Many ArrowDown presses move the active option below the 16rem list: it must scroll into view (the last row is "Show more").
    private static async Task CheckActiveVisibleAsync(IPage page, List<string> problems, string where)
    {
        const string activeIndex = "() => [...document.querySelectorAll('ul[role=listbox] li[role=option]')].findIndex(o => o.classList.contains('adminkit-picker-active'))";
        for (var step = 0; step < 9; step++)
        {
            await page.Keyboard.PressAsync("ArrowDown");
        }

        // The two earlier presses made the active option the third; nine more make it the eleventh, "Show more".
        try
        {
            await page.WaitForFunctionAsync("() => [...document.querySelectorAll('ul[role=listbox] li[role=option]')].findIndex(o => o.classList.contains('adminkit-picker-active')) === 10", null, new PageWaitForFunctionOptions { Timeout = 10000 });
        }
        catch (TimeoutException)
        {
            problems.Add($"{where}: the active option is {await page.EvaluateAsync<int>(activeIndex)} after eleven ArrowDown presses, expected 10");
            return;
        }

        // The scroll runs in the browser after the class change: give it a frame.
        await page.WaitForTimeoutAsync(200);
        var visible = await page.EvaluateAsync<bool>("() => { const o = document.querySelector('.adminkit-picker-active').getBoundingClientRect(); const l = document.querySelector('ul[role=listbox]').getBoundingClientRect(); return o.top >= l.top - 1 && o.bottom <= l.bottom + 1; }");
        if (!visible)
        {
            problems.Add($"{where}: the active option is outside the visible part of the list");
        }

        // Back to a real option, so that Enter selects a row and does not ask for the next page.
        await page.Keyboard.PressAsync("ArrowUp");
        await page.WaitForFunctionAsync("() => [...document.querySelectorAll('ul[role=listbox] li[role=option]')].findIndex(o => o.classList.contains('adminkit-picker-active')) === 9", null, new PageWaitForFunctionOptions { Timeout = 10000 });
    }

    private static async Task CheckGuardAsync(IPage page, string origin, List<string> problems)
    {
        await page.SetViewportSizeAsync(1280, 900);
        await OpenAsync(page, origin, "entities/ledger_line/edit?id=1", ".adminkit-picker-input");
        if (await AsksBeforeUnloadAsync(page))
        {
            problems.Add("guard: the browser asks before the tab closes while nothing changed");
        }

        await page.Locator(".adminkit-picker-input").FocusAsync();
        await page.Locator("ul[role=listbox] li[role=option]").First.WaitForAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await page.WaitForFunctionAsync("() => !!document.querySelector('.adminkit-picker-input').getAttribute('aria-activedescendant')");
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForFunctionAsync("() => document.querySelector('.adminkit-picker-input').value !== 'Entry 1'");

        // A link click on a changed form asks and Stay keeps the form.
        await page.Locator("a.adminkit-entity-back").ClickAsync();
        await page.Locator(".mud-dialog").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 10000 });
        if (!(await page.Locator(".mud-dialog").TextContentAsync() ?? string.Empty).Contains("Leave without saving?", StringComparison.Ordinal))
        {
            problems.Add("guard: the dialog has no question");
        }

        await page.Locator(".mud-dialog .adminkit-button-quiet").ClickAsync();
        await page.Locator(".mud-dialog").First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        if (!page.Url.Contains("/edit", StringComparison.Ordinal))
        {
            problems.Add($"guard: Stay left the form ({page.Url})");
        }

        // A tab close asks too: Blazor registered a beforeunload handler while the form is dirty.
        if (!await AsksBeforeUnloadAsync(page))
        {
            problems.Add("guard: the browser does not ask before the tab closes");
        }
    }

    // Blazor's handler cancels the beforeunload event; a page without a handler leaves it alone.
    private static Task<bool> AsksBeforeUnloadAsync(IPage page) =>
        page.EvaluateAsync<bool>("() => { const e = new Event('beforeunload', { cancelable: true }); window.dispatchEvent(e); return e.defaultPrevented; }");
}
