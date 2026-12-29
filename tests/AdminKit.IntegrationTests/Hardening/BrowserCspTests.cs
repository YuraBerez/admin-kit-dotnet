using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.Hardening;

/// <summary>
/// The admin pages in a real browser (Chromium) with the real headers: no CSP violation, and the
/// <c>Sec-Fetch-*</c>, hub <c>Origin</c> and cookie rules let a real sign-in and circuit work.
/// </summary>
public sealed class BrowserCspTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    // Runs before every page script; Playwright injects it outside the page CSP.
    private const string ViolationRecorder = """
        window.__cspViolations = [];
        document.addEventListener('securitypolicyviolation', e =>
          window.__cspViolations.push(e.violatedDirective + ' ' + (e.blockedURI || 'inline') + ' ' + (e.sourceFile || '') + ':' + e.lineNumber));
        """;

    [Fact]
    public async Task Sign_in_and_the_interactive_shell_run_without_a_csp_violation()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(postgres, kestrel: true);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        var origin = Origin(host);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await NewPageAsync(browser);
        var console = new List<string>();
        page.Console += (_, message) =>
        {
            if (message.Text.Contains("Content Security Policy", StringComparison.OrdinalIgnoreCase))
            {
                console.Add(message.Text);
            }
        };

        await page.GotoAsync(origin + "/admin/login");
        await AssertNoViolationAsync(page, "/login", console);
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await AssertNoViolationAsync(page, "/login/mfa", console);

        var hubConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.WebSocket += (_, socket) =>
        {
            if (socket.Url.Contains("/admin/_blazor", StringComparison.Ordinal))
            {
                socket.FrameReceived += (_, _) => hubConnected.TrySetResult();
            }
        };
        await page.FillAsync("#adminkit-code", host.Code(secret));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");

        // The circuit connects over the WebSocket (connect-src 'self', the hub Origin check, Sec-Fetch-Site).
        await hubConnected.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await page.WaitForTimeoutAsync(500);
        await AssertNoViolationAsync(page, "dashboard (interactive)", console);

        await page.GotoAsync(origin + "/admin/no-such-page");
        await AssertNoViolationAsync(page, "404", console);
    }

    [Fact]
    public async Task The_enrollment_page_with_its_qr_code_runs_without_a_csp_violation()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(postgres, kestrel: true);
        await host.CreateAdminAsync();
        var origin = Origin(host);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await NewPageAsync(browser);

        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/enroll**");

        // The QR code in the card (the theme switch icons are SVG too).
        Assert.Equal(1, await page.Locator(".adminkit-signin-card svg").CountAsync());
        await AssertNoViolationAsync(page, "/login/enroll", []);
    }

    [Fact]
    public async Task A_same_origin_script_without_the_nonce_is_blocked()
    {
        // An HTML injection in an admin page that loads a script URL of the own origin (an upload, a
        // host file). With 'strict-dynamic' the browser ignores 'self', so only the nonce counts.
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(postgres, kestrel: true);
        var origin = Origin(host);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await NewPageAsync(browser);
        await page.RouteAsync("**/admin/login", async route =>
        {
            var response = await route.FetchAsync();
            var html = (await response.TextAsync()).Replace("</body>", "<script src=\"/admin/_content/AdminKit/probe.js\"></script></body>", StringComparison.Ordinal);
            await route.FulfillAsync(new RouteFulfillOptions { Response = response, Body = html });
        });
        await page.RouteAsync("**/probe.js", route => route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "text/javascript",
            Body = "window.__probeRan = true;",
        }));

        await page.GotoAsync(origin + "/admin/login");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        Assert.False(await page.EvaluateAsync<bool>("window.__probeRan === true"), "The script without the nonce ran.");
        var violations = await page.EvaluateAsync<string[]>("window.__cspViolations");
        Assert.Contains(violations, v => v.Contains("probe.js", StringComparison.Ordinal));
    }

    // "localhost": the __Secure- cookie needs a secure context, and a browser treats http://localhost as one.
    private static string Origin(SignInHost host)
    {
        var address = host.Factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return "http://localhost:" + new Uri(address).Port;
    }

    private static async Task<IPage> NewPageAsync(IBrowser browser)
    {
        var context = await browser.NewContextAsync();
        await context.AddInitScriptAsync(ViolationRecorder);
        return await context.NewPageAsync();
    }

    private static async Task AssertNoViolationAsync(IPage page, string name, List<string> console)
    {
        var violations = await page.EvaluateAsync<string[]>("window.__cspViolations");
        Assert.True(violations.Length == 0 && console.Count == 0, $"CSP violations on {name}: {string.Join(" | ", violations.Concat(console))}");
    }
}
