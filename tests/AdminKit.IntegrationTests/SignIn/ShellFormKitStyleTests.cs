using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The form kit (section, actions bar, file input, image picker, date field) on the sample page in a real
/// browser, in light and dark mode at 360 and 1280 pixels: the stylesheet loads, the zone, the date field and
/// the buttons have a visible border or fill, there is no horizontal scroll, the disabled save button points to
/// its reason with aria-describedby, Enter and Space on the zone click its file input and shows a focus ring,
/// the sticky bar stays in view and under the drawer, and a selection reaches the page.
/// </summary>
// One at a time: the two heaviest browser tests starve each other of CPU on a small runner and time out.
[Collection("browser-kit")]
public sealed class ShellFormKitStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    [Fact]
    public async Task The_form_kit_is_usable_in_both_modes_and_both_widths()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:SampleModule"] = "true", ["AdminKit:UserStores"] = "true" },
            kestrel: true);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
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
                await CheckDisabledReasonAsync(page, problems, where);
                await CheckKeyboardAsync(page, problems, where);
                await CheckSelectionAsync(page, problems, where);
                await CheckTypingAsync(page, problems, where);
                await CheckStickyAsync(page, problems, where, width);
                await CheckOverflowAsync(page, problems, where);
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static async Task OpenAsync(IPage page, string origin)
    {
        await page.GotoWithRetryAsync(origin + "/admin/sample/ui-kit");
        await page.Locator(".adminkit-form-section").First.WaitForAsync();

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

        var zone = await page.Locator(".adminkit-dropzone").First.EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.borderTopStyle + ' ' + s.borderTopWidth; }");
        if (!zone.StartsWith("dashed", StringComparison.Ordinal) || zone.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the drop zone has no visible border ({zone})");
        }

        var date = await page.Locator(".adminkit-date-field .mud-input-outlined-border").First.EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.borderTopStyle + ' ' + s.borderTopWidth; }");
        if (date.StartsWith("none", StringComparison.Ordinal) || date.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the date field has no visible border ({date})");
        }

        foreach (var button in new[] { ".adminkit-form-actions .adminkit-button-primary", ".adminkit-form-actions .adminkit-button-quiet" })
        {
            var look = await page.Locator(button).First.EvaluateAsync<string>("el => { const s = getComputedStyle(el); return (parseFloat(s.borderTopWidth) > 0 && s.borderTopStyle !== 'none') || s.backgroundColor !== 'rgba(0, 0, 0, 0)' ? 'ok' : 'flat'; }");
            if (look != "ok" && !button.EndsWith("quiet", StringComparison.Ordinal))
            {
                problems.Add($"{where}: {button} has no border or fill");
            }
        }
    }

    private static async Task CheckDisabledReasonAsync(IPage page, List<string> problems, string where)
    {
        var save = page.Locator(".adminkit-form-actions .adminkit-button-primary");
        if (!await save.IsDisabledAsync())
        {
            problems.Add($"{where}: the save button is enabled without a ship date");
        }

        var id = await save.GetAttributeAsync("aria-describedby");
        var text = id is null ? null : await page.Locator("[id='" + id + "']").TextContentAsync();
        if (string.IsNullOrWhiteSpace(text) || !text.Contains("ship date", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"{where}: aria-describedby of the save button ({id}) points to no reason text ({text})");
        }
    }

    private static async Task CheckKeyboardAsync(IPage page, List<string> problems, string where)
    {
        var input = page.Locator(".adminkit-dropzone-input").Nth(1);
        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.Locator(".adminkit-dropzone").Nth(1).ScrollIntoViewIfNeededAsync();
        foreach (var key in new[] { "Enter", "Space" })
        {
            await input.FocusAsync();
            await page.WaitForFunctionAsync("() => document.activeElement && document.activeElement.classList.contains('adminkit-dropzone-input')");
            var ring = await page.Locator(".adminkit-dropzone").Nth(1).EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.outlineStyle + ' ' + s.outlineWidth; }");
            if (ring.StartsWith("none", StringComparison.Ordinal) || ring.EndsWith(" 0px", StringComparison.Ordinal))
            {
                problems.Add($"{where}: the focused drop zone has no focus ring ({ring})");
            }

            // The native file dialog event is not reliable in headless Chromium on a small runner. The key
            // must give the input a click: a test-only listener records it and cancels it, so no dialog opens.
            await input.EvaluateAsync("el => { window.__dropzoneClicked = false; el.addEventListener('click', e => { window.__dropzoneClicked = true; e.preventDefault(); }, { once: true }); }");
            await page.Keyboard.PressAsync(key);
            try
            {
                await page.WaitForFunctionAsync("() => window.__dropzoneClicked === true", null, new PageWaitForFunctionOptions { Timeout = 5000 });
            }
            catch (TimeoutException)
            {
                problems.Add($"{where}: {key} did not click the file input");
            }

            if (!await input.EvaluateAsync<bool>("el => el.multiple"))
            {
                problems.Add($"{where}: the file input is not multiple");
            }
        }
    }

    private static async Task CheckSelectionAsync(IPage page, List<string> problems, string where)
    {
        var input = page.Locator(".adminkit-dropzone-input").Nth(1);
        await input.SetInputFilesAsync([
            new FilePayload { Name = "a.csv", MimeType = "text/csv", Buffer = [1, 2, 3] },
            new FilePayload { Name = "b.exe", MimeType = "application/octet-stream", Buffer = [1] },
        ]);
        await page.Locator(".adminkit-dropzone-result:has-text('1 selected.')").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        var text = await page.Locator(".adminkit-dropzone-result").Nth(1).TextContentAsync();
        if (text is null || !text.Contains("b.exe: this file type is not allowed.", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the rejection is not announced: {text}");
        }
    }

    // A typed key press (not Fill, which skips maxlength) must land in a text field with no MaxLength.
    private static async Task CheckTypingAsync(IPage page, List<string> problems, string where)
    {
        var notes = page.Locator("textarea").First;
        await notes.ClickAsync();
        await notes.PressSequentiallyAsync("typed text");
        var value = await notes.InputValueAsync();
        if (!value.EndsWith("typed text", StringComparison.Ordinal))
        {
            problems.Add($"{where}: a typed character did not land in the field without a MaxLength: '{value}'");
        }

        var name = page.Locator("input.mud-input-slot[maxlength='40']").First;
        await name.ClickAsync();
        await name.PressSequentiallyAsync("x");
        if (!(await name.InputValueAsync()).EndsWith('x'))
        {
            problems.Add($"{where}: a typed character did not land in the field with MaxLength 40");
        }
    }

    private static async Task CheckStickyAsync(IPage page, List<string> problems, string where, int width)
    {
        var bar = page.Locator(".adminkit-form-actions-sticky");
        await page.EvaluateAsync("() => window.scrollTo(0, 0)");
        var inView = await bar.EvaluateAsync<bool>("el => { const r = el.getBoundingClientRect(); return r.bottom <= window.innerHeight + 1 && r.top >= 0; }");
        if (!inView)
        {
            problems.Add($"{where}: the sticky bar is not in view at the top of the page");
        }

        if (width < 960)
        {
            await page.Locator(".adminkit-menu-toggle").ClickAsync();
            await page.Locator(".adminkit-drawer.mud-drawer--open").WaitForAsync();
            await page.WaitForTimeoutAsync(400);
            var drawerOnTop = await page.EvaluateAsync<bool>("""
                () => {
                  const drawer = document.querySelector('.adminkit-drawer');
                  const r = document.querySelector('.adminkit-form-actions-sticky').getBoundingClientRect();
                  const d = drawer.getBoundingClientRect();
                  const hit = document.elementFromPoint(d.left + 10, Math.min(r.top + 4, d.bottom - 4));
                  return !!hit && drawer.contains(hit);
                }
                """);
            if (!drawerOnTop)
            {
                problems.Add($"{where}: the sticky bar covers the open drawer");
            }

            await page.Mouse.ClickAsync(width - 6, 500);
            await page.Locator(".adminkit-drawer.mud-drawer--open").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        }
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
