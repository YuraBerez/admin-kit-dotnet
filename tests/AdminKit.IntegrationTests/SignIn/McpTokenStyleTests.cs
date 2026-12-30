using AdminKit.IntegrationTests.Infrastructure;
using Deque.AxeCore.Playwright;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The MCP token section of the sessions pages in a real browser, in light and dark mode at 360 and 1280 pixels:
/// the stylesheet loads, inputs and buttons have a visible border or background, there is no horizontal scroll
/// (with the list, the create dialog, the show-once token and the manager section), the token shows once and is
/// gone from the page after Done, a revoke asks first, and axe finds nothing in any of these states. With
/// <c>ADMINKIT_SCREENSHOTS</c> set to a folder the test saves a screenshot of each state there.
/// </summary>
[Collection("browser-kit")]
public sealed class McpTokenStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string Probe = """
        () => {
          const transparent = c => c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c);
          const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility === 'visible'; };
          const problems = [];
          if (![...document.styleSheets].some(s => /adminkit(\.\w+)?\.css/.test(s.href || ''))) problems.push('adminkit.css is not loaded');
          const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
          if (overflow > 0) problems.push('horizontal overflow of ' + overflow + ' px');
          for (const border of [...document.querySelectorAll('.mud-input-outlined-border')].filter(e => visible(e.parentElement))) {
            const s = getComputedStyle(border);
            if (parseFloat(s.borderTopWidth) < 1 || s.borderTopStyle === 'none' || transparent(s.borderTopColor)) problems.push('an input has no visible border');
          }
          for (const button of [...document.querySelectorAll('.adminkit-button')].filter(visible)) {
            const s = getComputedStyle(button);
            const border = parseFloat(s.borderTopWidth) >= 1 && s.borderTopStyle !== 'none' && !transparent(s.borderTopColor);
            if (!border && transparent(s.backgroundColor) && !button.classList.contains('adminkit-button-quiet')) problems.push('button "' + button.textContent.trim() + '" has no border and no background');
          }
          return problems;
        }
        """;

    [Fact]
    public async Task The_token_section_is_usable_shows_the_token_once_and_passes_axe_in_both_modes_and_widths()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(postgres, extra: new Dictionary<string, string?> { ["AdminKit:Mcp"] = "true" }, kestrel: true);
        var owner = await host.CreateAdminAsync();
        var ownerSecret = await host.EnableTotpAsync(owner);
        var other = await host.CreateAdminAsync("other@example.com");
        var otherSecret = await host.EnableTotpAsync(other);
        var origin = await host.Factory.OriginAsync();
        var screenshots = Environment.GetEnvironmentVariable("ADMINKIT_SCREENSHOTS");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.LaunchAsync();

        // The other admin has one token, which the owner then sees in the manager section.
        var otherPage = await SignInAsync(browser, host, origin, "other@example.com", otherSecret, "light", 1280);
        await OpenAsync(otherPage, origin + "/admin/profile/sessions", "[data-mcp-section=own]");
        await CreateTokenAsync(otherPage, host, otherSecret, "ci agent");

        var page = await SignInAsync(browser, host, origin, "owner@example.com", ownerSecret, "light", 1280);
        var problems = new List<string>();
        foreach (var scheme in new[] { "light", "dark" })
        {
            await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = scheme == "dark" ? ColorScheme.Dark : ColorScheme.Light, ReducedMotion = ReducedMotion.Reduce });
            await page.EvaluateAsync($"() => localStorage.setItem('adminkit-theme', '{scheme}')");
            foreach (var width in new[] { 360, 1280 })
            {
                var where = $"{scheme} {width}px";
                await page.SetViewportSizeAsync(width, 900);

                // The own section: the list, the create dialog, and the token that shows once.
                await OpenAsync(page, origin + "/admin/profile/sessions", "[data-mcp-section=own]");
                await CheckAsync(page, problems, where + " own", screenshots, $"profile-{scheme}-{width}");

                await page.ClickAsync("[data-mcp-action=create]");
                await page.Locator(".adminkit-mcp-create input[data-mcp-field=name]").WaitForAsync();
                var sentence = await page.Locator("[data-mcp-stops]").InnerTextAsync();
                Check(sentence.StartsWith("This token stops when you change or reset your password,", StringComparison.Ordinal) && sentence.EndsWith("A normal sign-out does not stop it.", StringComparison.Ordinal), $"{where} dialog: the stop sentence is wrong", problems);
                Check(await page.Locator("input[data-mcp-field=read-only]").IsCheckedAsync(), $"{where} dialog: read only is not checked by default", problems);
                Check(await page.Locator("[data-mcp-field=lifetime]").InnerTextAsync() == "7 days", $"{where} dialog: the default lifetime is not 7 days", problems);
                Check(await page.Locator("[data-mcp-mfa=grade]").CountAsync() == 1, $"{where} dialog: no MFA grade line", problems);
                Check(await page.Locator("input[data-mcp-field=proof]").GetAttributeAsync("autocomplete") == "one-time-code", $"{where} dialog: the code field has no one-time-code hint", problems);
                await CheckAsync(page, problems, where + " dialog", screenshots, $"create-dialog-{scheme}-{width}");

                // A wrong code: the error shows on the field and in the alert, the field is empty again.
                await page.FillAsync("input[data-mcp-field=name]", $"agent {scheme} {width}");
                await page.FillAsync("input[data-mcp-field=proof]", host.Code(ownerSecret, TimeSpan.FromMinutes(5)));
                await page.ClickAsync("[data-mcp-action=submit]");
                await page.Locator("[data-mcp-error]").WaitForAsync();
                Check(await page.Locator("input[data-mcp-field=proof]").InputValueAsync() == string.Empty, $"{where} dialog: the code stays in the field after a refusal", problems);
                Check(await page.Locator("input[data-mcp-field=proof]").GetAttributeAsync("aria-invalid") == "true", $"{where} dialog: the refused field is not aria-invalid", problems);
                await CheckAsync(page, problems, where + " dialog error", screenshots, $"create-dialog-error-{scheme}-{width}");

                // Each issue needs a code of a new time step: the sign-in and the earlier issues used the older ones.
                host.Time.Advance(TimeSpan.FromSeconds(30));
                await page.FillAsync("input[data-mcp-field=proof]", host.Code(ownerSecret));
                await page.ClickAsync("[data-mcp-action=submit]");
                await page.Locator("input[data-mcp-token]").WaitForAsync();
                var token = await page.Locator("input[data-mcp-token]").InputValueAsync();
                Check(token.StartsWith("akmcp_", StringComparison.Ordinal), $"{where} show-once: the token has no akmcp_ prefix", problems);
                await CheckAsync(page, problems, where + " show-once", screenshots, $"token-shown-{scheme}-{width}");
                await page.ClickAsync("[data-mcp-action=done]");
                await page.Locator(".adminkit-mcp-create").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
                await page.Locator("[data-mcp-section=own] tbody tr", new PageLocatorOptions { HasText = $"agent {scheme} {width}" }).WaitForAsync();
                Check(!(await page.ContentAsync()).Contains(token, StringComparison.Ordinal), $"{where}: the token is still in the page after Done", problems);
                await page.ReloadAsync();
                await page.Locator("[data-mcp-section=own] tbody tr").First.WaitForAsync();
                Check(!(await page.ContentAsync()).Contains(token, StringComparison.Ordinal), $"{where}: the token shows again after a reload", problems);

                // The manager section of another admin's sessions page: list and revoke, no create.
                await OpenAsync(page, origin + $"/admin/admins/{other}/sessions", "[data-mcp-section=manager]");
                Check(await page.Locator("[data-mcp-section=manager] tbody tr", new PageLocatorOptions { HasText = "ci agent" }).CountAsync() == 1, $"{where} manager: the token of the other admin is missing", problems);
                Check(await page.Locator("[data-mcp-section=manager] [data-mcp-action=create]").CountAsync() == 0, $"{where} manager: it offers to create a token", problems);
                await CheckAsync(page, problems, where + " manager", screenshots, $"manager-{scheme}-{width}");
            }
        }

        // A revoke asks first: Cancel keeps the token, Revoke removes it.
        await page.SetViewportSizeAsync(1280, 900);
        await OpenAsync(page, origin + $"/admin/admins/{other}/sessions", "[data-mcp-section=manager]");
        var revoke = page.Locator("[data-mcp-section=manager] [data-mcp-action=revoke]").First;
        await revoke.ClickAsync();
        await page.Locator(".adminkit-confirm-message").WaitForAsync();
        await CheckAsync(page, problems, "revoke confirm", screenshots, "revoke-confirm");
        await page.ClickAsync(".adminkit-confirm .adminkit-button-quiet");
        await page.Locator(".adminkit-confirm-message").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        Check(await page.Locator("[data-mcp-section=manager] tbody tr").CountAsync() == 1, "Cancel removed the token", problems);
        await revoke.ClickAsync();
        await page.Locator(".adminkit-confirm-message").WaitForAsync();
        await page.ClickAsync(".adminkit-confirm .adminkit-button-danger");
        await page.Locator("[data-mcp-section=manager] .adminkit-state-empty").WaitForAsync();
        Assert.Equal(0L, await host.ScalarAsync<long>($"SELECT count(*) FROM admin.mcp_tokens WHERE admin_id = '{other}' AND revoked_at IS NULL"));

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static async Task<IPage> SignInAsync(IBrowser browser, SignInHost host, string origin, string email, byte[] secret, string theme, int width)
    {
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = width, Height = 900 }, ReducedMotion = ReducedMotion.Reduce });
        await context.AddInitScriptAsync($"try {{ if (!localStorage.getItem('adminkit-theme')) localStorage.setItem('adminkit-theme', '{theme}'); }} catch {{ }}");
        var page = await context.NewPageAsync();
        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", email);
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await page.FillAsync("#adminkit-code", host.Code(secret));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");
        return page;
    }

    private static async Task OpenAsync(IPage page, string url, string ready)
    {
        await page.GotoAsync(url);
        await page.Locator(ready).First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
        // A click while the page is only prerendered does nothing once the circuit takes over: wait for the circuit.
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForFunctionAsync("() => !document.querySelector('.adminkit-datatable-progress, .mud-progress-linear')", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForTimeoutAsync(500);
    }

    private static async Task CreateTokenAsync(IPage page, SignInHost host, byte[] secret, string name)
    {
        await page.ClickAsync("[data-mcp-action=create]");
        await page.FillAsync("input[data-mcp-field=name]", name);
        host.Time.Advance(TimeSpan.FromSeconds(30));
        await page.FillAsync("input[data-mcp-field=proof]", host.Code(secret));
        await page.ClickAsync("[data-mcp-action=submit]");
        await page.Locator("input[data-mcp-token]").WaitForAsync();
        await page.ClickAsync("[data-mcp-action=done]");
        await page.Locator("[data-mcp-section=own] tbody tr", new PageLocatorOptions { HasText = name }).WaitForAsync();
    }

    // The style probe, an axe scan and an optional screenshot of the state that the page shows now.
    private static async Task CheckAsync(IPage page, List<string> problems, string where, string? screenshots, string shot)
    {
        await page.WaitForTimeoutAsync(400);

        // A toast fades in: scan it when it is fully shown, not in the middle of the animation.
        await page.WaitForFunctionAsync("() => [...document.querySelectorAll('.mud-snackbar')].every(e => getComputedStyle(e).opacity === '1')", null, new PageWaitForFunctionOptions { Timeout = 10000 }).ContinueWith(_ => { });
        foreach (var problem in await page.EvaluateAsync<string[]>(Probe))
        {
            problems.Add($"{where}: {problem}");
        }

        var axe = await page.RunAxe();
        foreach (var violation in axe.Violations)
        {
            problems.Add($"{where}: axe {violation.Id} ({violation.Impact}) on {string.Join(", ", violation.Nodes.Select(n => n.Target + " " + string.Join(";", (n.Any ?? []).Select(c => c.Message))))}");
        }

        if (!string.IsNullOrEmpty(screenshots))
        {
            Directory.CreateDirectory(screenshots);
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(screenshots, shot + ".png"), FullPage = true });
        }
    }

    private static void Check(bool ok, string message, List<string> problems)
    {
        if (!ok)
        {
            problems.Add(message);
        }
    }
}
