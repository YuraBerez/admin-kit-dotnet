using System.Globalization;
using AdminKit.IntegrationTests.Infrastructure;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The visual baseline of the sample UI kit page. It takes a screenshot of the page in light and dark at
/// 360 and 1280 pixels (into <c>artifacts/uikit/</c>, which git ignores), and runs an axe accessibility
/// scan in both themes. The violations that axe finds today are recorded in
/// <c>Baselines/uikit-axe.txt</c>: a new violation fails the test, and so does a line that no longer
/// matches (a stale line). To record the current result, run the tests with <c>ADMINKIT_UPDATE_BASELINE=1</c>.
/// </summary>
public sealed class UiKitBaselineTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    [Fact]
    public async Task The_page_has_screenshots_and_only_the_recorded_accessibility_violations()
    {
        Assert.Equal(0, Install.Value);
        var root = FindRepositoryRoot();
        var shots = Path.Combine(root, "artifacts", "uikit");
        Directory.CreateDirectory(shots);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:SampleModule"] = "true", ["AdminKit:UserStores"] = "true" },
            kestrel: true);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        var origin = await host.Factory.OriginAsync();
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

        var nodes = new List<string>();
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            var theme = scheme.ToString().ToLowerInvariant();
            await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = scheme, ReducedMotion = ReducedMotion.Reduce });
            foreach (var width in new[] { 360, 1280 })
            {
                await page.SetViewportSizeAsync(width, 900);
                await OpenAsync(page, origin);
                await page.ScreenshotAsync(new PageScreenshotOptions
                {
                    Path = Path.Combine(shots, string.Create(CultureInfo.InvariantCulture, $"ui-kit-{theme}-{width}.png")),
                    FullPage = true,
                });
            }

            // The scan runs at the wide width: the narrow layout hides or reflows parts of the same page.
            await page.SetViewportSizeAsync(1280, 900);
            await OpenAsync(page, origin);
            nodes.AddRange(await ScanAsync(page, theme));

            // The theme switch: the opposite system setting with the theme chosen by the switch must give
            // the same page, so the same violations (the data-theme override and the media query agree).
            await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = scheme == ColorScheme.Light ? ColorScheme.Dark : ColorScheme.Light });
            await page.ClickAsync($".adminkit-appbar [data-adminkit-theme={theme}]");
            var switched = await ScanAsync(page, theme);
            await page.ClickAsync(".adminkit-appbar [data-adminkit-theme=auto]");
            Assert.Equal(nodes.Where(n => n.StartsWith(theme + " ", StringComparison.Ordinal)).Order(StringComparer.Ordinal), switched.Order(StringComparer.Ordinal));
        }

        // One line for each distinct target, with the number of nodes (a table has one chip for each row).
        var found = nodes.GroupBy(n => n, StringComparer.Ordinal).Select(g => $"{g.Key} x{g.Count()}").Order(StringComparer.Ordinal).ToList();
        var file = Path.Combine(root, "tests", "AdminKit.IntegrationTests", "Baselines", "uikit-axe.txt");
        if (Environment.GetEnvironmentVariable("ADMINKIT_UPDATE_BASELINE") == "1")
        {
            await File.WriteAllLinesAsync(file, found);
            return;
        }

        var recorded = (await File.ReadAllLinesAsync(file)).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        Assert.True(!found.Except(recorded).Any(), "New accessibility violations:" + Environment.NewLine + string.Join(Environment.NewLine, found.Except(recorded)));
        Assert.True(!recorded.Except(found).Any(), "Stale baseline lines (fixed or changed; update Baselines/uikit-axe.txt):" + Environment.NewLine + string.Join(Environment.NewLine, recorded.Except(found)));
    }

    private static async Task<List<string>> ScanAsync(IPage page, string theme)
    {
        var found = new List<string>();
        var result = await page.RunAxe();
        foreach (var violation in result.Violations)
        {
            foreach (var node in violation.Nodes)
            {
                found.Add($"{theme} {violation.Id} {Guid.Replace(node.Target.ToString(), "<guid>")}");
            }
        }

        return found;
    }

    private static readonly System.Text.RegularExpressions.Regex Guid = new("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));

    private static async Task OpenAsync(IPage page, string origin)
    {
        await page.GotoAsync(origin + "/admin/sample/ui-kit");
        await page.Locator(".sample-buttons").WaitForAsync();
        // The page is prerendered first: wait for the circuit, then for the data tables to load.
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.Locator("[data-sample=orders] tbody tr, [data-sample=orders] .adminkit-card").First.WaitForAsync();
        await page.Locator("[data-sample=activity] tbody tr, [data-sample=activity] .adminkit-card").First.WaitForAsync();
        // The tables have finished loading (their progress bar is gone), and the last new section (the Metrics
        // trend chart) is drawn. The page's own Loading state sample is static and stays on purpose.
        await page.Locator("[data-sample] .adminkit-datatable-progress").First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        await page.Locator(".sample-metrics svg").First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AdminKit.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("AdminKit.slnx not found above " + AppContext.BaseDirectory);
    }
}
