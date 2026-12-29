using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The shared UI (buttons, state views, confirm dialog, toasts, error view) in a real browser, in light
/// and dark mode at 360 and 1280 pixels: each button label has 4.5:1 contrast at rest and on hover (the
/// danger fill included), a disabled button has a plain solid border and the not-allowed cursor, the confirm
/// dialog and the toasts show, the error view shows a reference and no exception text and its retry
/// brings the page back, and there is no horizontal overflow.
/// </summary>
public sealed class ShellFoundationStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Brand = "#0F766E";

    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    // Composites a colour over its ancestors, so a translucent hover fill gives the colour that the eye sees.
    private const string ColorLib = """
        const parse = c => { const m = c.match(/rgba?\(([^)]+)\)/); const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number); return { r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1 }; };
        const over = (top, bottom) => ({ r: top.r * top.a + bottom.r * (1 - top.a), g: top.g * top.a + bottom.g * (1 - top.a), b: top.b * top.a + bottom.b * (1 - top.a), a: 1 });
        const backdrop = el => { const own = parse(getComputedStyle(el).backgroundColor); if (own.a >= 1) return own; const below = el.parentElement ? backdrop(el.parentElement) : { r: 255, g: 255, b: 255, a: 1 }; return own.a === 0 ? below : over(own, below); };
        const lum = c => { const f = v => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); }; return 0.2126 * f(c.r) + 0.7152 * f(c.g) + 0.0722 * f(c.b); };
        const ratio = (a, b) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };
        const label = el => ({ ...parse(getComputedStyle(el).color), a: 1 });
        """;

    private const string Contrast = "(sel) => { " + ColorLib + """
          const el = document.querySelector(sel);
          if (!el) return { error: 'no element ' + sel };
          const bg = backdrop(el);
          const s = getComputedStyle(el);
          return { ratio: ratio(label(el), bg), fill: !!(parse(s.backgroundColor).a > 0), cursor: s.cursor, borderStyle: s.borderTopStyle, borderWidth: s.borderTopWidth };
        }
        """;

    private const string Overflow = "() => document.documentElement.scrollWidth - document.documentElement.clientWidth";

    [Fact]
    public async Task The_shared_ui_is_readable_in_both_modes_and_both_widths()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            options: new Dictionary<string, string> { ["PrimaryColor"] = Brand },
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
                await page.SetViewportSizeAsync(width, 900);
                await OpenUiKitAsync(page, origin);
                await CheckButtonsAsync(page, problems, $"{scheme} {width}px");
                await CheckDialogAsync(page, problems, $"{scheme} {width}px");
                await CheckToastsAsync(page, problems, $"{scheme} {width}px");
                await CheckOverflowAsync(page, problems, $"{scheme} {width}px page");
                await CheckErrorViewAsync(page, problems, $"{scheme} {width}px");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static async Task OpenUiKitAsync(IPage page, string origin)
    {
        await page.GotoAsync(origin + "/admin/sample/ui-kit");
        await page.Locator(".sample-buttons").WaitForAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => [...document.styleSheets].some(s => /adminkit(\\.\\w+)?\\.css/.test(s.href || ''))"), "adminkit.css is not loaded");

        // A click while the page is only prerendered does nothing once the circuit takes over: wait for the circuit.
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForTimeoutAsync(500);
    }

    private static async Task CheckButtonsAsync(IPage page, List<string> problems, string where)
    {
        var buttons = page.Locator(".sample-buttons .adminkit-button");
        var count = await buttons.CountAsync();
        Assert.Equal(6, count);
        for (var i = 0; i < count; i++)
        {
            var button = buttons.Nth(i);
            await button.EvaluateAsync("(el, i) => el.setAttribute('data-probe', 'b' + i)", i);
            var name = $"{where} button \"{(await button.TextContentAsync())!.Trim()}\"";
            var disabled = await button.IsDisabledAsync();
            var rest = await page.EvaluateAsync<Probe>(Contrast, $"[data-probe=b{i}]");
            if (disabled)
            {
                if (rest.BorderStyle != "solid")
                {
                    problems.Add($"{name}: disabled border is {rest.BorderStyle}, not solid");
                }

                if (rest.Cursor != "not-allowed")
                {
                    problems.Add($"{name}: disabled cursor is {rest.Cursor}");
                }

                if (rest.Ratio < 3.0)
                {
                    problems.Add($"{name}: disabled label contrast {rest.Ratio:0.00}");
                }

                continue;
            }

            if (rest.Ratio < 4.5)
            {
                problems.Add($"{name}: label contrast {rest.Ratio:0.00} at rest");
            }

            await button.HoverAsync();
            await page.WaitForTimeoutAsync(450);
            var hover = await page.EvaluateAsync<Probe>(Contrast, $"[data-probe=b{i}]");
            if (hover.Ratio < 4.5)
            {
                problems.Add($"{name}: label contrast {hover.Ratio:0.00} on hover");
            }

            await page.Mouse.MoveAsync(0, 0);
        }
    }

    private static async Task CheckDialogAsync(IPage page, List<string> problems, string where)
    {
        await page.ClickAsync(".sample-actions >> text=Ask");
        var danger = page.Locator(".mud-dialog .adminkit-button-danger");
        await danger.WaitForAsync();
        await danger.EvaluateAsync("el => el.setAttribute('data-probe', 'danger')");
        var rest = await page.EvaluateAsync<Probe>(Contrast, "[data-probe=danger]");
        if (rest.Ratio < 4.5 || !rest.Fill)
        {
            problems.Add($"{where} danger button in the dialog: contrast {rest.Ratio:0.00}, fill {rest.Fill}");
        }

        await danger.HoverAsync();
        await page.WaitForTimeoutAsync(450);
        var hover = await page.EvaluateAsync<Probe>(Contrast, "[data-probe=danger]");
        if (hover.Ratio < 4.5)
        {
            problems.Add($"{where} danger button in the dialog on hover: contrast {hover.Ratio:0.00}");
        }

        await CheckOverflowAsync(page, problems, $"{where} dialog");
        await page.ClickAsync(".mud-dialog .adminkit-button-quiet");
        await page.Locator(".mud-dialog").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        await page.Locator(".sample-answer:has-text('cancelled')").WaitForAsync();
    }

    private static async Task CheckToastsAsync(IPage page, List<string> problems, string where)
    {
        await page.ClickAsync(".sample-actions >> text=Toasts");
        await page.Locator(".mud-snackbar").First.WaitForAsync();
        var text = string.Join(" | ", await page.Locator(".mud-snackbar").AllTextContentsAsync());
        foreach (var expected in new[] { "Saved.", "Nothing changed.", "The order is old.", "The order could not be saved.", "Reference: 0123abcd" })
        {
            if (!text.Contains(expected, StringComparison.Ordinal))
            {
                problems.Add($"{where} toasts: no \"{expected}\" in \"{text}\"");
            }
        }

        await CheckOverflowAsync(page, problems, $"{where} toasts");
        await page.EvaluateAsync("() => document.querySelectorAll('.mud-snackbar').forEach(s => s.remove())");
    }

    private static async Task CheckErrorViewAsync(IPage page, List<string> problems, string where)
    {
        await page.ClickAsync(".sample-actions >> text=Fail");
        // The page is replaced by the error view of the layout.
        await page.Locator(".sample-buttons").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        await page.Locator(".adminkit-state-error").WaitForAsync();
        var shown = await page.Locator("main").InnerTextAsync();
        if (shown.Contains("A failure of the sample page", StringComparison.Ordinal))
        {
            problems.Add($"{where} error view shows the exception text");
        }

        if (!System.Text.RegularExpressions.Regex.IsMatch(shown, "Reference: \\S{8,}"))
        {
            problems.Add($"{where} error view has no reference: {shown}");
        }

        await CheckOverflowAsync(page, problems, $"{where} error view");
        await page.ClickAsync(".adminkit-state-error button");
        await page.Locator(".sample-buttons").WaitForAsync();
    }

    private static async Task CheckOverflowAsync(IPage page, List<string> problems, string where)
    {
        var overflow = await page.EvaluateAsync<int>(Overflow);
        if (overflow > 0)
        {
            problems.Add($"{where}: horizontal overflow of {overflow} px");
        }
    }

    private sealed class Probe
    {
        public double Ratio { get; set; }

        public bool Fill { get; set; }

        public string Cursor { get; set; } = string.Empty;

        public string BorderStyle { get; set; } = string.Empty;
    }
}
