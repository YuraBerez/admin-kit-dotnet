using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AdminKit.IntegrationTests.Infrastructure;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// An axe accessibility scan of every admin page that the test host serves, in light and dark (the theme
/// switch sets <c>data-theme</c>) at 1280 and 360 pixels: the sign-in pages, the shell, the identity pages, the user
/// and entity pages, the profile pages and the pages of the Files, FeatureFlags, StoreBilling, Quiz, Challenges and
/// Mcp (the token section of the sessions pages) modules. One host and one browser serve all pages. The violations that remain are recorded in
/// <c>Baselines/axe-pages.txt</c>, one line for each page, rule and target: a new violation fails the test,
/// and so does a line that no longer matches (a stale line). To record the current result, run the test with
/// <c>ADMINKIT_UPDATE_BASELINE=1</c>. The full axe report goes to <c>artifacts/axe/report.txt</c>.
/// </summary>
public sealed partial class AxeEveryPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string Header = "# axe violations that remain on the admin pages: theme, page, rule, target, number of nodes. Empty means none. Update with ADMINKIT_UPDATE_BASELINE=1.";

    private readonly string _files = Directory.CreateTempSubdirectory("adminkit-axe-").FullName;

    // The pages that need a sign-in. A page that opens other pages (a list with a detail link) names the links to follow.
    private static readonly (string Path, string[] Follow)[] Pages =
    [
        ("/admin/", []),
        ("/admin/admins", [@"/admin/admins/[0-9a-f-]{36}$"]),
        ("/admin/admins/invite", []),
        ("/admin/roles", [@"/admin/roles/[0-9a-f-]{36}$"]),
        ("/admin/roles/new", []),
        ("/admin/audit", []),
        ("/admin/profile", []),
        ("/admin/profile/mfa", []),
        ("/admin/profile/sessions", []),
        ("/admin/users/customer", [@"/details\?id="]),
        ("/admin/users/partner", [@"/details\?id="]),
        ("/admin/entities/product", [@"/details\?"]),
        ("/admin/entities/product/new", []),
        ("/admin/entities/ledger_entry", []),
        ("/admin/billing/catalog", []),
        ("/admin/billing/dead-letters", []),
        ("/admin/files", []),
        ("/admin/flags", []),
        ("/admin/adminkit_quiz", [@"/admin/adminkit_quiz/[0-9a-f-]{36}$"]),
        ("/admin/adminkit_challenges", [@"/admin/adminkit_challenges/[0-9a-f-]{36}$"]),
        ("/admin/sample/orders", []),
        ("/admin/step-up", []),
        ("/admin/access-denied", []),
        ("/admin/no-such-page", []),
        ("/admin/users/nothing", []),
    ];

    // The pages that do not need a sign-in, or that a half-finished sign-in shows.
    private static readonly string[] SignInPages = ["/admin/login", "/admin/reset-password", "/admin/invite", "/admin/setup"];

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.None, 1000)]
    private static partial Regex Guid();

    [Fact]
    public async Task Every_page_has_only_the_recorded_accessibility_violations_in_light_and_dark()
    {
        Assert.Equal(0, Install.Value);
        var root = FindRepositoryRoot();
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?>
            {
                ["AdminKit:SampleModule"] = "true",
                ["AdminKit:UserStores"] = "true",
                ["AdminKit:Billing"] = "true",
                ["AdminKit:Entities"] = "true",
                ["AdminKit:FeatureFlags"] = "true",
                ["AdminKit:Quiz"] = "true",
                ["AdminKit:Challenges"] = "true",
                ["AdminKit:Mcp"] = "true",
                ["AdminKit:HealthChecks"] = "true",
                ["AdminKit:Files"] = _files,
            },
            kestrel: true);
        var origin = await host.Factory.OriginAsync();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.LaunchAsync();

        var found = new List<string>();
        var report = new StringBuilder();
        var visited = new List<string>();
        var adminNumber = 0;
        string NextEmail() => string.Create(CultureInfo.InvariantCulture, $"axe{++adminNumber}@example.com");

        var draftsCreated = false;
        foreach (var (theme, width) in new[] { ("light", 1280), ("dark", 1280), ("light", 360), ("dark", 360) })
        {
            var label = $"{theme}@{width}";
            // Signed out: the sign-in pages.
            var context = await NewContextAsync(browser, theme, width);
            var page = await context.NewPageAsync();
            foreach (var path in SignInPages)
            {
                await ScanAsync(page, origin, path, label, found, report, visited);
            }

            // A half-finished sign-in: the second step (code), the recovery page, and the enrolment of an admin without MFA.
            var email = NextEmail();
            var secret = await host.EnableTotpAsync(await host.CreateAdminAsync(email));
            await SubmitPasswordAsync(page, origin, email);
            await ScanAsync(page, origin, null, label, found, report, visited);
            await ScanAsync(page, origin, "/admin/login/recovery", label, found, report, visited);
            await context.CloseAsync();

            context = await NewContextAsync(browser, theme, width);
            page = await context.NewPageAsync();
            email = NextEmail();
            await host.CreateAdminAsync(email);
            await SubmitPasswordAsync(page, origin, email);
            await ScanAsync(page, origin, null, label, found, report, visited);
            await ScanAsync(page, origin, "/admin/login/enroll", label, found, report, visited);
            await context.CloseAsync();

            // Signed in as a super admin: the shell and the module pages.
            context = await NewContextAsync(browser, theme, width);
            page = await context.NewPageAsync();
            email = NextEmail();
            secret = await host.EnableTotpAsync(await host.CreateAdminAsync(email));
            await SubmitPasswordAsync(page, origin, email);
            await page.FillAsync("#adminkit-code", host.Code(secret));
            await page.ClickAsync("button[type=submit]");
            await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");

            if (!draftsCreated)
            {
                await CreateFirstDraftsAsync(page, origin);
                draftsCreated = true;
            }

            var queue = new Queue<(string Path, string[] Follow)>(Pages);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (queue.TryDequeue(out var item))
            {
                if (!seen.Add(Normalize(item.Path)))
                {
                    continue;
                }

                await ScanAsync(page, origin, item.Path, label, found, report, visited);
                foreach (var pattern in item.Follow)
                {
                    var hrefs = await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('a[href]')].map(a => a.href)");
                    var next = hrefs.Select(h => new Uri(new Uri(page.Url), h).PathAndQuery).FirstOrDefault(h => Regex.IsMatch(h, pattern, RegexOptions.None, TimeSpan.FromSeconds(1)));
                    if (next is not null)
                    {
                        queue.Enqueue((next, []));
                        // The edit form of an entity row, and the sessions of an admin.
                        if (next.Contains("/entities/", StringComparison.Ordinal) && next.Contains("/details", StringComparison.Ordinal))
                        {
                            queue.Enqueue((next.Replace("/details", "/edit", StringComparison.Ordinal), []));
                        }

                        if (next.StartsWith("/admin/admins/", StringComparison.Ordinal))
                        {
                            queue.Enqueue((next + "/sessions", []));
                        }
                    }
                }
            }

            await context.CloseAsync();
        }

        Directory.CreateDirectory(Path.Combine(root, "artifacts", "axe"));
        await File.WriteAllTextAsync(Path.Combine(root, "artifacts", "axe", "report.txt"), string.Join(Environment.NewLine, visited.Select(v => "visited " + v)) + Environment.NewLine + report);

        // One line for each distinct page, rule and target, with the number of nodes (a table has one chip for each row).
        var lines = found.GroupBy(n => n, StringComparer.Ordinal).Select(g => $"{g.Key} x{g.Count()}").Order(StringComparer.Ordinal).ToList();
        var file = Path.Combine(root, "tests", "AdminKit.IntegrationTests", "Baselines", "axe-pages.txt");
        if (Environment.GetEnvironmentVariable("ADMINKIT_UPDATE_BASELINE") == "1")
        {
            await File.WriteAllLinesAsync(file, [Header, .. lines]);
            return;
        }

        var recorded = (await File.ReadAllLinesAsync(file)).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        Assert.True(!lines.Except(recorded).Any(), "New accessibility violations:" + Environment.NewLine + string.Join(Environment.NewLine, lines.Except(recorded)));
        Assert.True(!recorded.Except(lines).Any(), "Stale baseline lines (fixed or changed; update Baselines/axe-pages.txt):" + Environment.NewLine + string.Join(Environment.NewLine, recorded.Except(lines)));
    }

    public void Dispose() => Directory.Delete(_files, recursive: true);

    private static async Task<IBrowserContext> NewContextAsync(IBrowser browser, string theme, int width)
    {
        // The viewport and the stored choice of the theme switch: the init script runs before the page paints.
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = 900 },
            ColorScheme = ColorScheme.Light,
            ReducedMotion = ReducedMotion.Reduce,
        });
        await context.AddInitScriptAsync($"try {{ localStorage.setItem('adminkit-theme', '{theme}'); }} catch {{ }}");
        return context;
    }

    private static async Task SubmitPasswordAsync(IPage page, string origin, string email)
    {
        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", email);
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => !new Uri(url).AbsolutePath.EndsWith("/admin/login", StringComparison.Ordinal));
    }

    // The first quiz and challenge are drafts that the test creates through the pages, so their editors have a subject.
    private static async Task CreateFirstDraftsAsync(IPage page, string origin)
    {
        foreach (var (path, area, key) in new[] { ("/admin/adminkit_quiz", "quiz", "axe-quiz"), ("/admin/adminkit_challenges", "challenges", "axe-challenge") })
        {
            await OpenAsync(page, origin + path);
            await page.ClickAsync("[data-action=create]");
            await page.FillAsync($".adminkit-{area}-new-title input", "Axe draft");
            await page.FillAsync($".adminkit-{area}-new-key input", key);
            await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create", Exact = false }).Last.ClickAsync();
            await page.WaitForURLAsync(url => new Uri(url).AbsolutePath.Split('/').Length > 3 && Guid().IsMatch(url));
        }
    }

    private static string Normalize(string path) => Guid().Replace(path, "<id>");

    private static async Task OpenAsync(IPage page, string url)
    {
        await page.GotoWithRetryAsync(url);
        if (await page.Locator("script[src*='blazor']").CountAsync() > 0)
        {
            await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        }

        try
        {
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new PageWaitForLoadStateOptions { Timeout = 15000 });
        }
        catch (TimeoutException)
        {
            // A page with a live connection never goes idle; the checks below decide when it is ready.
        }

        // The data has loaded when no progress bar is left, and the render has settled.
        await page.WaitForFunctionAsync("() => !document.querySelector('.adminkit-datatable-progress, .mud-progress-linear')", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForTimeoutAsync(400);
    }

    // Scans the page at the path, or the page that the browser shows now when the path is null.
    private static async Task ScanAsync(IPage page, string origin, string? path, string theme, List<string> found, StringBuilder report, List<string> visited)
    {
        if (path is not null)
        {
            await OpenAsync(page, origin + path);
        }

        var shown = Normalize(new Uri(page.Url).PathAndQuery);
        var label = shown.Replace("?id=", "?id=", StringComparison.Ordinal);
        // The query of a link is data (an ID or a key): the line names the page by its path.
        var key = Regex.Replace(label, @"\?.*$", "", RegexOptions.None, TimeSpan.FromSeconds(1));
        visited.Add($"{theme} {path ?? "(current)"} -> {shown}");
        var result = await page.RunAxe();
        foreach (var violation in result.Violations)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"{theme} {key} {violation.Id} [{violation.Impact}] {violation.Help}");
            foreach (var node in violation.Nodes)
            {
                found.Add($"{theme} {key} {violation.Id} {Guid().Replace(node.Target.ToString(), "<guid>")}");
                report.AppendLine(CultureInfo.InvariantCulture, $"    {node.Target} :: {string.Join("; ", (node.Any ?? []).Concat(node.All ?? []).Concat(node.None ?? []).Select(c => c.Message))}");
            }
        }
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
