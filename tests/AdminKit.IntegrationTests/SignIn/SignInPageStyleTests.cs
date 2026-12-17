using System.Text;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Shell;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The static sign-in pages in a real browser (Chromium): the stylesheet is loaded and wins over the
/// MudBlazor reset, every input and button has its real style (border or background, padding, the
/// theme font and colours), the page has no horizontal overflow at 360 and 1280 pixels, in light and
/// dark mode, and the header shows the host product name and logo. No screenshot comparison.
/// </summary>
public sealed class SignInPageStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string ProductName = "Acme Admin";
    private const string Brand = "#0F766E";

    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private static readonly string Logo = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"32\" height=\"32\"><rect width=\"32\" height=\"32\" rx=\"6\" fill=\"#594ae2\"/></svg>"));

    // Returns the style problems of the page; an empty list is a pass. The primary colour is the
    // button background of the colour scheme: the host brand colour (AdminTheme, light or dark).
    // The page runs with reduced motion, so no colour transition is in progress when it is read.
    private const string StyleProblems = """
        ([productName, primary]) => {
          const problems = [];
          const transparent = c => c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c);
          if (![...document.styleSheets].some(s => /\/adminkit(\.\w+)?\.css$/.test((s.href || '').split('?')[0]))) problems.push('adminkit.css is not loaded');
          const root = document.querySelector('.adminkit-signin');
          if (!root) return ['no .adminkit-signin'];
          if (!getComputedStyle(root).getPropertyValue('--adminkit-primary').trim()) problems.push('the theme variables are not applied');
          const name = document.querySelector('.adminkit-signin-header .adminkit-product');
          if (!name || name.textContent.trim() !== productName) problems.push('header: ' + (name ? name.textContent.trim() : 'no product name'));
          const logo = document.querySelector('.adminkit-signin-header img.adminkit-logo');
          if (!logo || !logo.complete || logo.naturalWidth === 0) problems.push('the logo is not shown');
          const controls = [...document.querySelectorAll('.adminkit-signin-card input:not([type=hidden]), .adminkit-signin-card button')];
          if (controls.length === 0) problems.push('no input or button');
          const card = getComputedStyle(document.querySelector('.adminkit-signin-card')).backgroundColor;
          for (const el of controls) {
            const s = getComputedStyle(el);
            const r = el.getBoundingClientRect();
            const id = el.tagName.toLowerCase() + (el.id ? '#' + el.id : '');
            if (r.width < 100 || r.height < 36 || s.visibility !== 'visible' || s.display === 'none') problems.push(id + ': not visible (' + r.width + 'x' + r.height + ')');
            const border = parseFloat(s.borderTopWidth) >= 1 && s.borderTopStyle !== 'none' && !transparent(s.borderTopColor) && s.borderTopColor !== card;
            const background = !transparent(s.backgroundColor) && s.backgroundColor !== card;
            if (!border && !background) problems.push(id + ': no border and no background');
            if (parseFloat(s.paddingLeft) < 8 || parseFloat(s.paddingTop) < 4) problems.push(id + ': no padding');
            if (!s.fontFamily.includes('Roboto')) problems.push(id + ': font ' + s.fontFamily);
            if (el.tagName === 'BUTTON' && s.backgroundColor !== primary) problems.push(id + ': background ' + s.backgroundColor + ', not ' + primary);
          }
          const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
          if (overflow > 0) problems.push('horizontal overflow of ' + overflow + ' px');
          return problems;
        }
        """;

    [Fact]
    public async Task The_pages_without_an_admin_have_their_styles()
    {
        await using var run = await StartAsync(admin: AdminSetup.None);
        var page = run.Page;

        foreach (var path in new[] { "setup", "invite", "reset-password", "login" })
        {
            await page.GotoWithRetryAsync(run.Origin + "/admin/" + path);
            await AssertStylesAsync(page, path);
        }

        // The error state of the login page.
        await page.FillAsync("#adminkit-email", "nobody@example.com");
        await page.FillAsync("#adminkit-password", "wrong password");
        await page.ClickAsync("button[type=submit]");
        await page.Locator(".adminkit-signin-error").WaitForAsync();
        await AssertStylesAsync(page, "login (error)");
    }

    [Fact]
    public async Task The_enrollment_page_has_its_styles()
    {
        await using var run = await StartAsync(admin: AdminSetup.WithoutMfa);
        var page = run.Page;

        await SubmitPasswordAsync(run);
        await page.WaitForURLAsync("**/admin/login/enroll**");
        await AssertStylesAsync(page, "login/enroll");
    }

    [Fact]
    public async Task The_two_factor_pages_and_the_shell_have_their_styles_and_the_product_name()
    {
        await using var run = await StartAsync(admin: AdminSetup.WithMfa);
        var page = run.Page;

        await SubmitPasswordAsync(run);
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await AssertStylesAsync(page, "login/mfa");

        await page.GotoWithRetryAsync(run.Origin + "/admin/login/recovery");
        await AssertStylesAsync(page, "login/recovery");

        await page.GotoWithRetryAsync(run.Origin + "/admin/login/mfa");
        await page.FillAsync("#adminkit-code", run.Host.Code(run.Secret!));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");
        // The brand and the title are set after the first render: wait for them, do not read them once.
        await Assertions.Expect(page.Locator(".adminkit-product").First).ToHaveTextAsync(ProductName);
        await Assertions.Expect(page).ToHaveTitleAsync(new System.Text.RegularExpressions.Regex(" - " + System.Text.RegularExpressions.Regex.Escape(ProductName) + "$"));

        await page.GotoWithRetryAsync(run.Origin + "/admin/step-up");
        await AssertStylesAsync(page, "step-up");
    }

    private static async Task AssertStylesAsync(IPage page, string name)
    {
        var problems = new List<string>();
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = scheme, ReducedMotion = ReducedMotion.Reduce });
            var primary = Rgb(scheme == ColorScheme.Dark ? Theme.DarkPrimary : Theme.LightPrimary);
            foreach (var width in new[] { 360, 1280 })
            {
                await page.SetViewportSizeAsync(width, 800);
                var found = await SettledProblemsAsync(page, primary);
                problems.AddRange(found.Select(p => $"{scheme} {width}px: {p}"));
            }
        }

        Assert.True(problems.Count == 0, $"/{name}: {string.Join(" | ", problems)}");
    }

    // A change of the colour scheme or the viewport starts CSS transitions and can start a font load. Wait for
    // that state (fonts ready, no running animation or transition, one frame to apply the layout), then read once:
    // a style defect is a failure, not something to read again until it is gone.
    private static async Task<string[]> SettledProblemsAsync(IPage page, string primary)
    {
        await page.EvaluateAsync("""
            async () => {
              await document.fonts.ready;
              await Promise.all(document.getAnimations().map(a => a.finished.catch(() => { })));
              await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
            }
            """);
        return await page.EvaluateAsync<string[]>(StyleProblems, new object[] { ProductName, primary });
    }

    private static AdminTheme Theme { get; } = new(Brand);

    private static string Rgb(string hex) =>
        $"rgb({Convert.ToInt32(hex[1..3], 16)}, {Convert.ToInt32(hex[3..5], 16)}, {Convert.ToInt32(hex[5..7], 16)})";

    private static async Task SubmitPasswordAsync(Run run)
    {
        await run.Page.GotoWithRetryAsync(run.Origin + "/admin/login");
        await run.Page.FillAsync("#adminkit-email", "owner@example.com");
        await run.Page.FillAsync("#adminkit-password", SignInHost.Password);
        await run.Page.ClickAsync("button[type=submit]");
    }

    private async Task<Run> StartAsync(AdminSetup admin)
    {
        Assert.Equal(0, Install.Value);
        var host = await SignInHost.CreateAsync(
            postgres,
            options: new Dictionary<string, string> { ["ProductName"] = ProductName, ["LogoUrl"] = Logo, ["PrimaryColor"] = Brand },
            kestrel: true);
        byte[]? secret = null;
        if (admin != AdminSetup.None)
        {
            var id = await host.CreateAdminAsync();
            if (admin == AdminSetup.WithMfa)
            {
                secret = await host.EnableTotpAsync(id);
            }
        }

        // "localhost": the __Secure- cookie needs a secure context, and a browser treats http://localhost as one.
        var origin = await host.Factory.OriginAsync();
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.LaunchAsync();
        var page = await browser.NewPageAsync();
        return new Run(host, playwright, browser, page, origin, secret);
    }

    private enum AdminSetup
    {
        None,
        WithoutMfa,
        WithMfa,
    }

    private sealed record Run(SignInHost Host, IPlaywright Playwright, IBrowser Browser, IPage Page, string Origin, byte[]? Secret) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Browser.DisposeAsync();
            Playwright.Dispose();
            await Host.DisposeAsync();
        }
    }
}
