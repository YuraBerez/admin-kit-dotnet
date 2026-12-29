using System.Net;
using Microsoft.Playwright;
using Testcontainers.PostgreSql;

namespace AdminKit.PackageTests;

/// <summary>
/// The feature flags module in a host that uses the packed packages (not project references): the page, a
/// change of a declared key, a new dynamic key, the client endpoint, and the style at 360 and 1280 pixels.
/// </summary>
public sealed class PackagedFlagsTests(PackagedHost packages) : IClassFixture<PackagedHost>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task The_packed_host_changes_a_key_makes_a_dynamic_key_serves_the_endpoint_and_the_page_is_styled()
    {
        Assert.Equal(0, Microsoft.Playwright.Program.Main(["install", "chromium"]));
        var dir = await packages.BuildFlagsHostAsync("flags");
        var connection = _postgres.GetConnectionString();
        var passwordEnvironment = new Dictionary<string, string> { ["ADMINKIT_SUPERADMIN_PASSWORD"] = PackagedBrowser.Password };
        var migrate = await PackagedHost.RunCommandAsync(dir, connection, passwordEnvironment, "migrate");
        Assert.True(migrate.ExitCode == 0, migrate.Output);
        var create = await PackagedHost.RunCommandAsync(dir, connection, passwordEnvironment, "create-superadmin", "--email", "owner@example.com");
        Assert.True(create.ExitCode == 0, create.Output);

        var problems = await PackagedHost.RunHostAsync(dir, connection, new Dictionary<string, string>(), async origin =>
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            Assert.Contains("\"Banner:Text\":\"Welcome\"", await http.GetStringAsync(new Uri(origin + "/remote-config")), StringComparison.Ordinal);

            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            var page = await browser.NewPageAsync();
            await PackagedBrowser.SignInAsync(page, origin);

            await page.GotoAsync(origin + "/admin/flags");
            await page.Locator("tbody tr").First.WaitForAsync();
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            var found = await PackagedBrowser.StyleProblemsAsync(page, "list", InputProblems);

            await page.Locator("[data-flag-key='Banner:Text'] [data-action='flags-edit']").ClickAsync();
            await page.Locator(".adminkit-flags-panel").WaitForAsync();
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "change panel", InputProblems));
            await page.FillAsync(".adminkit-flags-text textarea", "Hello");
            await page.FillAsync(".adminkit-flags-reason textarea", "Change the banner");
            await page.ClickAsync(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)");
            await page.Locator(".adminkit-flags-message").WaitForAsync(new LocatorWaitForOptions { Timeout = 15000 });
            Assert.Equal("Override", await page.Locator("[data-flag-key='Banner:Text'] .adminkit-flags-source").InnerTextAsync());
            Assert.Contains("\"Banner:Text\":\"Hello\"", await http.GetStringAsync(new Uri(origin + "/remote-config")), StringComparison.Ordinal);

            await page.ClickAsync("[data-action='flags-new-key']");
            await page.Locator(".adminkit-flags-panel").WaitForAsync();
            await page.FillAsync(".adminkit-flags-name input", "Promo:Text");
            await page.FillAsync(".adminkit-flags-max-length input", "100");
            await page.FillAsync(".adminkit-flags-text textarea", "Spring sale");
            await page.Locator(".adminkit-flags-public-switch").ClickAsync();
            await page.FillAsync(".adminkit-flags-reason textarea", "Spring campaign");
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "new key panel", InputProblems));
            await page.ClickAsync(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)");
            await page.Locator(".adminkit-flags-message").WaitForAsync(new LocatorWaitForOptions { Timeout = 15000 });
            Assert.Contains("\"RemoteConfig:Promo:Text\":\"Spring sale\"", await http.GetStringAsync(new Uri(origin + "/remote-config")), StringComparison.Ordinal);
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "saved", InputProblems));
            return found;
        });

        Assert.True(problems.Count == 0, string.Join(" | ", problems));
    }

    [Fact]
    public async Task The_endpoint_of_the_packed_host_answers_304_for_the_same_etag()
    {
        var dir = await packages.BuildFlagsHostAsync("flags-etag");

        var statuses = await PackagedHost.RunHostAsync(dir, _postgres.GetConnectionString(), new Dictionary<string, string>(), async origin =>
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var first = await http.GetAsync(new Uri(origin + "/remote-config"));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin + "/remote-config"));
            request.Headers.TryAddWithoutValidation("If-None-Match", first.Headers.ETag!.ToString());
            using var second = await http.SendAsync(request);
            return (first.StatusCode, second.StatusCode);
        });

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NotModified), statuses);
    }

    // Every visible input has an outline with a visible border (the style of the page is not the browser default).
    private const string InputProblems = """
        () => {
          const problems = [];
          const transparent = c => c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c);
          const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility === 'visible'; };
          const page = document.querySelector('.adminkit-page');
          if (!page) return ['no .adminkit-page'];
          for (const input of [...page.querySelectorAll('.mud-input')].filter(visible)) {
            const outline = input.querySelector('.mud-input-outlined-border');
            if (!outline) { problems.push('an input is not outlined'); continue; }
            const s = getComputedStyle(outline);
            if (parseFloat(s.borderTopWidth) < 1 || transparent(s.borderTopColor)) problems.push('an input has no visible border');
          }
          return problems;
        }
        """;
}
