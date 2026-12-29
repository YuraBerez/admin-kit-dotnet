using System.Text;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Shell;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The pages after sign-in in a real browser (Chromium): the stylesheets are loaded, the theme has
/// the host brand colour (light and dark from the system setting), the app bar is a surface with a
/// bottom border and the product name, every input and button has a visible border or
/// background, and the page has no horizontal overflow at 360 and 1280 pixels. No screenshot
/// comparison. With <c>ADMINKIT_SCREENSHOTS</c> set to a directory, the test also saves a
/// screenshot of each page at 1280 pixels in light and dark mode.
/// </summary>
public sealed class ShellPageStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string ProductName = "Acme Admin";
    private const string Brand = "#0F766E";

    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private static readonly string Logo = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"32\" height=\"32\"><rect width=\"32\" height=\"32\" rx=\"6\" fill=\"#0f766e\"/></svg>"));

    // Returns the style problems of the page; an empty list is a pass.
    private const string StyleProblems = """
        ([productName, primary]) => {
          const problems = [];
          const transparent = c => c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c);
          const sheets = [...document.styleSheets].map(s => (s.href || '').split('?')[0]);
          if (!sheets.some(h => /\/adminkit(\.\w+)?\.css$/.test(h))) problems.push('adminkit.css is not loaded');
          if (!sheets.some(h => /\/MudBlazor\.min(\.\w+)?\.css$/.test(h))) problems.push('MudBlazor.min.css is not loaded');
          const root = getComputedStyle(document.documentElement);
          const themePrimary = root.getPropertyValue('--mud-palette-primary').trim();
          if (themePrimary !== primary) problems.push('primary ' + themePrimary + ', not ' + primary);
          const surface = root.getPropertyValue('--mud-palette-surface').trim();
          const bar = document.querySelector('.adminkit-appbar');
          if (!bar) return problems.concat('no app bar');
          const barStyle = getComputedStyle(bar);
          const probe = document.createElement('div');
          probe.style.color = surface;
          document.body.appendChild(probe);
          const surfaceRgb = getComputedStyle(probe).color;
          probe.remove();
          if (barStyle.backgroundColor !== surfaceRgb) problems.push('app bar background ' + barStyle.backgroundColor + ', not the surface ' + surfaceRgb);
          if (parseFloat(barStyle.borderBottomWidth) < 1 || transparent(barStyle.borderBottomColor)) problems.push('app bar has no bottom border');
          const name = bar.querySelector('.adminkit-product');
          if (!name || name.textContent.trim() !== productName) problems.push('app bar: ' + (name ? name.textContent.trim() : 'no product name'));
          const logo = bar.querySelector('img.adminkit-logo');
          if (!logo || !logo.complete || logo.naturalWidth === 0) problems.push('the logo is not shown');
          const page = document.querySelector('.adminkit-page');
          if (!page) return problems.concat('no .adminkit-page');
          if (!page.querySelector('.adminkit-page-header h1')) problems.push('no page title');
          const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility === 'visible'; };
          const background = el => { let e = el; while (e) { const c = getComputedStyle(e).backgroundColor; if (!transparent(c)) return c; e = e.parentElement; } return 'rgb(255, 255, 255)'; };
          for (const input of [...page.querySelectorAll('.mud-input')].filter(visible)) {
            const label = input.querySelector('input, textarea, .mud-select-input');
            const id = 'input ' + (input.closest('[class*="adminkit-"]')?.className.match(/adminkit-[\w-]+/)?.[0] || '');
            const outline = input.querySelector('.mud-input-outlined-border');
            if (!outline) { problems.push(id + ': not outlined'); continue; }
            const s = getComputedStyle(outline);
            if (parseFloat(s.borderTopWidth) < 1 || transparent(s.borderTopColor) || s.borderTopColor === background(input)) problems.push(id + ': no visible border');
            if (label && input.getBoundingClientRect().height < 32) problems.push(id + ': too small');
          }
          const buttons = [...document.querySelectorAll('.adminkit-page .mud-button-root:not(.mud-icon-button), .adminkit-appbar .adminkit-signout')]
            .filter(visible).filter(b => !b.closest('th'));
          for (const button of buttons) {
            const s = getComputedStyle(button);
            const id = 'button "' + button.textContent.trim() + '"';
            const border = parseFloat(s.borderTopWidth) >= 1 && s.borderTopStyle !== 'none' && !transparent(s.borderTopColor) && s.borderTopColor !== background(button.parentElement);
            const fill = !transparent(s.backgroundColor) && s.backgroundColor !== background(button.parentElement);
            // A quiet button (Cancel) is text only by design: its text must still stand out from the surface.
            const quiet = button.classList.contains('adminkit-button-quiet');
            if (quiet) {
              if (transparent(s.color) || s.color === background(button.parentElement)) problems.push(id + ': quiet button text does not stand out');
            } else if (!border && !fill) problems.push(id + ': no border and no background');
          }
          const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
          if (overflow > 0) {
            const wide = [...document.body.querySelectorAll('*')].filter(e => e.getBoundingClientRect().right > document.documentElement.clientWidth + 1).pop();
            problems.push('horizontal overflow of ' + overflow + ' px (' + (wide ? wide.tagName.toLowerCase() + '.' + [...wide.classList].join('.') : '?') + ')');
          }
          return problems;
        }
        """;

    [Fact]
    public async Task The_pages_after_sign_in_have_their_styles_and_the_brand_colour()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            options: new Dictionary<string, string> { ["ProductName"] = ProductName, ["LogoUrl"] = Logo, ["PrimaryColor"] = Brand },
            extra: new Dictionary<string, string?> { ["AdminKit:TestModule"] = "true", ["AdminKit:UserStores"] = "true", ["AdminKit:Entities"] = "true" },
            kestrel: true);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        await host.CreateAdminAsync("second@example.com");
        var origin = await host.Factory.OriginAsync();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.LaunchAsync();
        var page = await browser.NewPageAsync();

        await page.GotoWithRetryAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await page.FillAsync("#adminkit-code", host.Code(secret));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");

        await CheckAsync(page, "dashboard");
        await OpenAsync(page, origin, "admins", ".adminkit-table");
        await CheckAsync(page, "admins");
        await page.ClickAsync(".adminkit-table tbody a");
        await page.Locator(".adminkit-admin-details").First.WaitForAsync();
        await CheckAsync(page, "admin-detail");
        await OpenAsync(page, origin, "admins/invite", ".adminkit-invite-email");
        await CheckAsync(page, "admin-invite");
        await OpenAsync(page, origin, "roles", ".adminkit-table");
        await CheckAsync(page, "roles");
        await page.ClickAsync(".adminkit-table tbody a");
        await page.Locator(".adminkit-role-permissions").First.WaitForAsync();
        await CheckAsync(page, "role-read-only");
        await OpenAsync(page, origin, "roles/new", ".adminkit-picker-module");
        await CheckAsync(page, "role-editor");
        await OpenAsync(page, origin, "audit", ".adminkit-audit-filters");
        await CheckAsync(page, "audit");
        await OpenAsync(page, origin, "users/customer", "[data-users=list] tbody tr");
        await CheckAsync(page, "users");
        await page.ClickAsync(".adminkit-user-link");
        await page.Locator(".adminkit-user-header").First.WaitForAsync();
        await CheckAsync(page, "user-detail");
        await OpenAsync(page, origin, "entities/product", ".adminkit-entities");
        await CheckAsync(page, "entity-list");
        await page.Locator(".adminkit-entity-select input").First.CheckAsync();
        await page.ClickAsync(".adminkit-entities-bulk [data-adminkit-action='entities.product.delete']");
        await page.Locator(".adminkit-action-reason").First.WaitForAsync();
        await CheckAsync(page, "entity-bulk");
        await page.ClickAsync(".adminkit-action-cancel");

        // The export is a download: the page and its circuit stay.
        var download = await page.RunAndWaitForDownloadAsync(() => page.ClickAsync("[data-action='export']"));
        Assert.Matches(@"^product-\d{8}T\d{6}Z\.csv$", download.SuggestedFilename);
        await SwitchDeletedOnAsync(page);
        await page.Locator("[data-adminkit-action='entities.product.restore']").First.WaitForAsync();
        await CheckAsync(page, "entity-list-deleted");
        await OpenAsync(page, origin, "entities/product", ".adminkit-entities");
        await page.ClickAsync(".adminkit-entity-link");
        await page.Locator(".adminkit-entity-fields").First.WaitForAsync();
        await CheckAsync(page, "entity-detail");
        await page.ClickAsync("[data-action='delete']");
        await page.Locator(".adminkit-entity-delete-reason").First.WaitForAsync();
        await CheckAsync(page, "entity-delete");
        await page.ClickAsync("[data-action='edit']");
        await page.Locator(".adminkit-entity-form").First.WaitForAsync();
        await CheckAsync(page, "entity-edit");
        await OpenAsync(page, origin, "entities/product/new", ".adminkit-entity-form");
        await CheckAsync(page, "entity-new");
        await OpenAsync(page, origin, "entities/ledger_line", ".adminkit-entities");
        await CheckAsync(page, "entity-reference-list");
        await OpenAsync(page, origin, "entities/ledger_line/edit?id=1", ".adminkit-picker-input");
        await CheckAsync(page, "entity-reference-edit");

        // The static 404 page has the same theme, without a circuit.
        await page.GotoWithRetryAsync(origin + "/admin/no-such-page");
        await CheckAsync(page, "not-found");
    }

    // The switch changes the URL in the page (history.pushState), so there is no load event to wait for.
    // A click while the page is only prerendered does nothing once the circuit takes over, so click again
    // while the switch is off, until the URL has the flag.
    private static async Task SwitchDeletedOnAsync(IPage page)
    {
        var toggle = page.Locator(".adminkit-entities-deleted input");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!page.Url.Contains("deleted=true", StringComparison.Ordinal))
        {
            Assert.True(DateTime.UtcNow < deadline, "The deleted switch did not change the URL.");
            if (!await toggle.IsCheckedAsync())
            {
                await toggle.ClickAsync();
            }

            try
            {
                await Assertions.Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("deleted=true"), new() { Timeout = 1000 });
            }
            catch (PlaywrightException)
            {
                // Not yet: the circuit is not live. Try again.
            }
        }
    }

    private static async Task OpenAsync(IPage page, string origin, string path, string ready)
    {
        await page.GotoWithRetryAsync(origin + "/admin/" + path);
        await page.Locator(ready).First.WaitForAsync();
    }

    private static async Task CheckAsync(IPage page, string name)
    {
        var theme = new AdminTheme(Brand);
        var screenshots = Environment.GetEnvironmentVariable("ADMINKIT_SCREENSHOTS");
        var problems = new List<string>();
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = scheme, ReducedMotion = ReducedMotion.Reduce });
            var primary = Rgba(scheme == ColorScheme.Dark ? theme.DarkPrimary : theme.LightPrimary);
            foreach (var width in new[] { 360, 1280 })
            {
                await page.SetViewportSizeAsync(width, 800);
                // MudBlazor closes the responsive drawer after a resize, with a short delay.
                await page.WaitForTimeoutAsync(500);
                var found = await page.EvaluateAsync<string[]>(StyleProblems, new object[] { ProductName, primary });
                problems.AddRange(found.Select(p => $"{scheme} {width}px: {p}"));
            }

            if (!string.IsNullOrEmpty(screenshots))
            {
                await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(screenshots, $"{name}-{scheme.ToString().ToLowerInvariant()}.png"), FullPage = true });
            }
        }

        Assert.True(problems.Count == 0, $"{name}: {string.Join(" | ", problems)}");
    }

    private static string Rgba(string hex) =>
        $"rgba({Convert.ToInt32(hex[1..3], 16)},{Convert.ToInt32(hex[3..5], 16)},{Convert.ToInt32(hex[5..7], 16)},1)";
}
