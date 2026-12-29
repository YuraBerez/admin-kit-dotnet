using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The sessions pages (own and of another admin) in a real browser, in light and dark mode at 360 and 1280 pixels:
/// the stylesheet loads, buttons have a visible border or background, there is no horizontal scroll (also with a
/// long device text), and the end flow asks first, ends the session and shows the list again.
/// </summary>
[Collection("browser-kit")]
public sealed class SessionsStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string Overflow = "() => document.documentElement.scrollWidth - document.documentElement.clientWidth";

    [Fact]
    public async Task The_sessions_pages_are_usable_in_both_modes_and_both_widths_and_end_a_session()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(postgres, kestrel: true);
        var adminId = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(adminId);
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
        var longDevice = new string('W', 90);
        await host.ExecuteAsync($$"""
            INSERT INTO admin.admin_sessions (id, admin_id, security_stamp, created_at, last_seen_at, expires_at, device, ip_summary)
            SELECT gen_random_uuid(), id, security_stamp, timestamptz '2026-12-04 11:50+00', timestamptz '2026-12-04 11:59+00', timestamptz '2026-12-05 00:00+00',
                '{{longDevice}}', '2001:db8:1:2::' FROM admin.admins;
            INSERT INTO admin.admin_sessions (id, admin_id, security_stamp, created_at, last_seen_at, expires_at, device, ip_summary)
            SELECT gen_random_uuid(), id, security_stamp, timestamptz '2026-12-04 11:40+00', timestamptz '2026-12-04 11:55+00', timestamptz '2026-12-05 00:00+00',
                'Firefox on Windows', '203.0.113.0' FROM admin.admins;
            """);

        var problems = new List<string>();
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = scheme, ReducedMotion = ReducedMotion.Reduce });
            foreach (var width in new[] { 360, 1280 })
            {
                await page.SetViewportSizeAsync(width, 900);
                await CheckAsync(page, origin, "profile/sessions", problems, $"{scheme} {width}px own");
                await CheckAsync(page, origin, $"admins/{adminId}/sessions", problems, $"{scheme} {width}px admin");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        // The end flow: it asks first, then ends the session and shows the list again.
        await page.SetViewportSizeAsync(1280, 900);
        await OpenAsync(page, origin, "profile/sessions");
        var rows = page.Locator(".adminkit-session-row");
        Assert.Equal(3, await rows.CountAsync());
        await page.Locator("[data-session-button=end]").First.ClickAsync();
        await page.Locator(".adminkit-confirm-message").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await page.Locator(".mud-dialog .adminkit-button-quiet").ClickAsync();
        Assert.Equal(3, await rows.CountAsync());
        await page.Locator("[data-session-button=end]").First.ClickAsync();
        await page.Locator(".mud-dialog .adminkit-button-danger").ClickAsync();
        await page.WaitForFunctionAsync("() => document.querySelectorAll('.adminkit-session-row').length === 2", null, new PageWaitForFunctionOptions { Timeout = 10000 });
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_sessions WHERE revoked_at IS NOT NULL"));
        Assert.Equal(1L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.audit_entries WHERE action = 'admins.session.revoke'"));
    }

    private static async Task OpenAsync(IPage page, string origin, string path)
    {
        await page.GotoAsync(origin + "/admin/" + path);
        await page.Locator(".adminkit-session-row").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });

        // A click while the page is only prerendered does nothing once the circuit takes over: wait for the circuit.
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForTimeoutAsync(500);
    }

    private static async Task CheckAsync(IPage page, string origin, string path, List<string> problems, string where)
    {
        await OpenAsync(page, origin, path);
        if (!await page.EvaluateAsync<bool>("() => [...document.styleSheets].some(s => /adminkit(\\.\\w+)?\\.css/.test(s.href || ''))"))
        {
            problems.Add($"{where}: adminkit.css is not loaded");
        }

        var overflow = await page.EvaluateAsync<int>(Overflow);
        if (overflow > 0)
        {
            problems.Add($"{where}: horizontal overflow of {overflow} px");
        }

        var button = await page.Locator("[data-session-button=end-all]").First.EvaluateAsync<string>(
            "el => { const s = getComputedStyle(el); return s.borderTopStyle + ' ' + s.borderTopWidth + ' ' + s.backgroundColor; }");
        if ((button.StartsWith("none", StringComparison.Ordinal) || button.Contains(" 0px ", StringComparison.Ordinal)) && button.EndsWith("rgba(0, 0, 0, 0)", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the end-all button has no visible border or background ({button})");
        }

        if (await page.Locator(".adminkit-session-row .adminkit-status-chip").CountAsync() != (path.StartsWith("profile", StringComparison.Ordinal) ? 1 : 0)
            && path.StartsWith("profile", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the current session is not marked");
        }
    }
}
