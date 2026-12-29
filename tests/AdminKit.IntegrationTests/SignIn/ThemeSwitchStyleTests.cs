using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Shell;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The theme switch and the one focus ring in a real browser (Chromium): automatic follows the system
/// setting, light and dark override it on the sign-in page and in the shell, the choice stays after a
/// reload, a host can hide the switch, and a focused control has the ring of the focus token.
/// </summary>
public sealed class ThemeSwitchStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Brand = "#0F766E";

    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private static AdminTheme Theme { get; } = new(Brand);

    [Fact]
    public async Task The_switch_overrides_the_system_setting_and_the_choice_stays_after_a_reload()
    {
        await using var run = await StartAsync(showSwitch: true);
        var page = run.Page;
        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = ColorScheme.Light, ReducedMotion = ReducedMotion.Reduce });
        await page.GotoWithRetryAsync(run.Origin + "/admin/login");

        // Automatic: the light system setting gives the light surface, and no data-theme.
        Assert.Equal("true", await page.GetAttributeAsync("[data-adminkit-theme=auto]", "aria-pressed"));
        Assert.Null(await page.GetAttributeAsync("html", "data-theme"));
        Assert.Equal(Rgb("#FAFAFA"), await BackgroundAsync(page));

        await page.ClickAsync("[data-adminkit-theme=dark]");
        Assert.Equal("dark", await page.GetAttributeAsync("html", "data-theme"));
        Assert.Equal("true", await page.GetAttributeAsync("[data-adminkit-theme=dark]", "aria-pressed"));
        Assert.Equal("false", await page.GetAttributeAsync("[data-adminkit-theme=auto]", "aria-pressed"));
        var dark = await BackgroundAsync(page);
        Assert.NotEqual(Rgb("#FAFAFA"), dark);
        Assert.Equal(Rgb(Theme.DarkPrimary), await PrimaryButtonAsync(page));

        // The choice is kept: a reload shows the dark theme at once.
        await page.ReloadAsync();
        Assert.Equal("dark", await page.GetAttributeAsync("html", "data-theme"));
        Assert.Equal(dark, await BackgroundAsync(page));
        Assert.Equal("true", await page.GetAttributeAsync("[data-adminkit-theme=dark]", "aria-pressed"));

        // Light wins over a dark system setting.
        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = ColorScheme.Dark });
        await page.ClickAsync("[data-adminkit-theme=light]");
        Assert.Equal(Rgb("#FAFAFA"), await BackgroundAsync(page));
        Assert.Equal(Rgb(Theme.LightPrimary), await PrimaryButtonAsync(page));

        // Automatic follows the dark system setting again.
        await page.ClickAsync("[data-adminkit-theme=auto]");
        Assert.Null(await page.GetAttributeAsync("html", "data-theme"));
        Assert.Equal(dark, await BackgroundAsync(page));
    }

    [Fact]
    public async Task The_switch_works_in_the_shell_after_sign_in()
    {
        await using var run = await StartAsync(showSwitch: true);
        var page = run.Page;
        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = ColorScheme.Light, ReducedMotion = ReducedMotion.Reduce });
        await SignInAsync(run);

        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.ClickAsync(".adminkit-appbar [data-adminkit-theme=dark]");
        Assert.Equal("dark", await page.GetAttributeAsync("html", "data-theme"));
        // The app bar is the surface of the dark theme (--mud-palette-surface), not white.
        var bar = await page.EvaluateAsync<string>("() => getComputedStyle(document.querySelector('.adminkit-appbar')).backgroundColor");
        Assert.Equal(Rgb("#18181B"), bar);
        Assert.Equal("true", await page.GetAttributeAsync(".adminkit-appbar [data-adminkit-theme=dark]", "aria-pressed"));

        // The switch fits in the app bar at 360 px, and the page does not overflow.
        await page.SetViewportSizeAsync(360, 800);
        // The drawer closes and the layout settles after the resize: wait for a state without overflow.
        await page.WaitForFunctionAsync("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth", null, new PageWaitForFunctionOptions { Timeout = 10000 });
        var barBox = await page.Locator(".adminkit-appbar").BoundingBoxAsync();
        var switchBox = await page.Locator(".adminkit-appbar .adminkit-theme-switch").BoundingBoxAsync();
        Assert.True(switchBox!.X + switchBox.Width <= 360 && barBox!.Width <= 360, "the switch is inside the 360 px app bar");
    }

    [Fact]
    public async Task A_focused_control_has_the_ring_of_the_focus_token_and_cards_are_flat()
    {
        await using var run = await StartAsync(showSwitch: true);
        var page = run.Page;
        await page.GotoWithRetryAsync(run.Origin + "/admin/login");

        await page.Keyboard.PressAsync("Tab");
        await page.FocusAsync("button[type=submit]");
        await page.Keyboard.PressAsync("Shift+Tab");
        await page.Keyboard.PressAsync("Tab");
        var ring = await page.EvaluateAsync<string[]>("""
            () => { const s = getComputedStyle(document.activeElement); return [s.outlineStyle, s.outlineWidth, s.outlineColor, s.outlineOffset]; }
            """);
        Assert.Equal(["solid", "2px", Rgb(Theme.LightPrimary), "2px"], ring);

        var shadow = await page.EvaluateAsync<string>("() => getComputedStyle(document.querySelector('.adminkit-signin-card')).boxShadow");
        Assert.Equal("none", shadow);
    }

    [Fact]
    public async Task The_sign_in_page_has_no_accessibility_violations_in_light_and_dark()
    {
        await using var run = await StartAsync(showSwitch: true);
        var page = run.Page;
        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.Reduce });
        await page.GotoWithRetryAsync(run.Origin + "/admin/login");

        foreach (var theme in new[] { "light", "dark" })
        {
            await page.ClickAsync($"[data-adminkit-theme={theme}]");
            await page.EvaluateAsync("async () => { await Promise.all(document.getAnimations().map(a => a.finished.catch(() => { }))); }");
            var result = await page.RunAxe();
            Assert.True(result.Violations.Length == 0, theme + ": " + string.Join(", ", result.Violations.Select(v => v.Id)));
        }
    }

    [Fact]
    public async Task A_host_can_hide_the_switch()
    {
        await using var run = await StartAsync(showSwitch: false);
        await run.Page.GotoWithRetryAsync(run.Origin + "/admin/login");

        Assert.Equal(0, await run.Page.Locator("[data-adminkit-theme]").CountAsync());
        Assert.Equal(0, await run.Page.Locator("script[src*=adminkit-theme]").CountAsync());
    }

    private static async Task<string> BackgroundAsync(IPage page)
    {
        await page.EvaluateAsync("async () => { await Promise.all(document.getAnimations().map(a => a.finished.catch(() => { }))); }");
        return await page.EvaluateAsync<string>("() => getComputedStyle(document.querySelector('.adminkit-signin')).backgroundColor");
    }

    private static Task<string> PrimaryButtonAsync(IPage page) =>
        page.EvaluateAsync<string>("() => getComputedStyle(document.querySelector('.adminkit-signin-card button')).backgroundColor");

    private static string Rgb(string hex) =>
        $"rgb({Convert.ToInt32(hex[1..3], 16)}, {Convert.ToInt32(hex[3..5], 16)}, {Convert.ToInt32(hex[5..7], 16)})";

    private static async Task SignInAsync(Run run)
    {
        await run.Page.GotoWithRetryAsync(run.Origin + "/admin/login");
        await run.Page.FillAsync("#adminkit-email", "owner@example.com");
        await run.Page.FillAsync("#adminkit-password", SignInHost.Password);
        await run.Page.ClickAsync("button[type=submit]");
        await run.Page.WaitForURLAsync("**/admin/login/mfa**");
        await run.Page.FillAsync("#adminkit-code", run.Host.Code(run.Secret));
        await run.Page.ClickAsync("button[type=submit]");
        await run.Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");
    }

    private async Task<Run> StartAsync(bool showSwitch)
    {
        Assert.Equal(0, Install.Value);
        var host = await SignInHost.CreateAsync(
            postgres,
            options: new Dictionary<string, string> { ["PrimaryColor"] = Brand, ["ShowThemeSwitch"] = showSwitch ? "true" : "false" },
            kestrel: true);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        var origin = await host.Factory.OriginAsync();
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.LaunchAsync();
        var page = await browser.NewPageAsync();
        return new Run(host, playwright, browser, page, origin, secret);
    }

    private sealed record Run(SignInHost Host, IPlaywright Playwright, IBrowser Browser, IPage Page, string Origin, byte[] Secret) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Browser.DisposeAsync();
            Playwright.Dispose();
            await Host.DisposeAsync();
        }
    }
}
