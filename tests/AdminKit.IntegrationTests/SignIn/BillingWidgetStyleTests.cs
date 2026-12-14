using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.TestHost;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The subscription widgets on the dashboard of the test host with the StoreBilling EF Core store (PostgreSQL), in a
/// real browser: the numbers come from the seeded grants, the dead-letter widget links to its page, the stylesheet
/// loads, the tiles have a border or a fill, and there is no horizontal scroll at 360 and 1280 pixels in light and dark mode.
/// </summary>
public sealed class BillingWidgetStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string Probe = """
        () => {
          const widget = id => document.querySelector(`[data-adminkit-widget="${id}"]`);
          const tile = (id) => widget(id)?.querySelector('.adminkit-stat-tile');
          const box = el => { const r = el.getBoundingClientRect(); return { left: r.left, right: r.right, width: r.width }; };
          const s = tile('billing.active') ? getComputedStyle(tile('billing.active')) : null;
          return {
            overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
            cssLoaded: [...document.styleSheets].some(x => /adminkit(\.\w+)?\.css/.test(x.href || '')),
            tileBorder: s ? parseFloat(s.borderTopWidth) : -1,
            tileFill: s ? s.backgroundColor : '',
            viewport: window.innerWidth,
            tiles: ['billing.active', 'billing.activity', 'billing.trials', 'billing.dead-letters'].map(id => { const t = tile(id); return t ? box(t) : null; }),
            active: tile('billing.active')?.querySelector('.adminkit-stat-value')?.textContent ?? '',
            stores: [...(widget('billing.active')?.querySelectorAll('.adminkit-billing-stores li') ?? [])].map(li => li.textContent.replace(/\s+/g, ' ').trim()),
            hasChart: !!widget('billing.active')?.querySelector('.adminkit-trend-line'),
            metrics: widget('billing.activity')?.querySelectorAll('[data-adminkit-billing-metric]').length ?? 0,
            deadLetters: tile('billing.dead-letters')?.querySelector('.adminkit-stat-value')?.textContent ?? '',
            deadLettersHref: widget('billing.dead-letters')?.querySelector('a')?.getAttribute('href') ?? '',
            sandbox: !!widget('billing.active')?.querySelector('.adminkit-billing-sandbox input'),
            note: widget('billing.active')?.querySelector('.adminkit-billing-note')?.textContent ?? '',
          };
        }
        """;

    [Fact]
    public async Task The_billing_widgets_show_the_stored_numbers_and_fit_both_widths_in_both_modes()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:Billing"] = "ef" },
            kestrel: true);
        await SeedAsync(host);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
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

        var problems = new List<string>();
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = scheme, ReducedMotion = ReducedMotion.Reduce });
            foreach (var width in new[] { 360, 1280 })
            {
                var where = $"{scheme} {width}px";
                await page.SetViewportSizeAsync(width, 900);
                await page.GotoAsync(origin + "/admin/");

                // The widgets load after the first render: wait for the dead-letter tile, the last one to load.
                foreach (var selector in new[]
                {
                    "[data-adminkit-widget='billing.dead-letters'] .adminkit-stat-tile",
                    "[data-adminkit-widget='billing.activity'] .adminkit-stat-tile",
                    "[data-adminkit-widget='billing.trials'] .adminkit-stat-tile",
                    "[data-adminkit-widget='billing.active'] .adminkit-trend-line",
                })
                {
                    try
                    {
                        await page.Locator(selector).First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000, State = WaitForSelectorState.Attached });
                    }
                    catch (TimeoutException)
                    {
                        throw new Xunit.Sdk.XunitException($"{where}: '{selector}' did not show. The page shows: {await page.InnerTextAsync("main")}");
                    }
                }

                var probe = await page.EvaluateAsync<Probed>(Probe);

                Check(probe.CssLoaded, $"{where}: adminkit.css is not loaded", problems);
                Check(probe.Overflow <= 0, $"{where}: horizontal overflow of {probe.Overflow} px", problems);
                Check(probe.TileBorder > 0 || (probe.TileFill != "rgba(0, 0, 0, 0)" && probe.TileFill != "transparent"), $"{where}: the tile has no border and no fill", problems);
                Check(probe.Tiles.All(t => t is { Width: > 100 } && t.Left >= 0 && t.Right <= probe.Viewport), $"{where}: a tile is missing or outside the viewport", problems);
                Check(probe.Active == "2", $"{where}: active subscribers are '{probe.Active}', expected 2", problems);
                Check(probe.Stores.SequenceEqual(["App Store 1", "Google Play 1"]), $"{where}: stores are '{string.Join("|", probe.Stores)}'", problems);
                Check(probe.HasChart, $"{where}: the trend chart has no line", problems);
                Check(probe.Metrics == 4, $"{where}: {probe.Metrics} metric groups, expected 4", problems);
                Check(probe.DeadLetters == "2", $"{where}: dead letters are '{probe.DeadLetters}', expected 2", problems);
                Check(probe.DeadLettersHref == "billing/dead-letters", $"{where}: the dead-letter link is '{probe.DeadLettersHref}'", problems);
                Check(probe.Sandbox && probe.Note.Contains("StoreBilling 1.1.0", StringComparison.Ordinal), $"{where}: the sandbox toggle or the 1.1.0 note is missing", problems);
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>Creates the tables of the EF Core store and stores two active subscriptions of two stores.</summary>
    private static async Task SeedAsync(SignInHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestBillingDbContext>().GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IEntitlementStore>();
        var now = host.Time.GetUtcNow();
        foreach (var (kind, key, subject) in new[] { (Store.AppStore, "2000000123456789", "u-1"), (Store.GooglePlay, "gp-token-0123456789012345", "u-2") })
        {
            await store.UpsertStoreGrantAsync(new StoreGrant
            {
                Store = kind,
                Environment = StoreEnvironment.Production,
                Kind = GrantKind.Subscription,
                StoreKey = key,
                Subject = new EntitlementSubject("user", subject),
                Items = [new LineItem { ProductId = "premium", PlanId = "yearly" }],
                SubscriptionStatus = SubscriptionStatus.Active,
                ExpiresAt = now.AddDays(10),
                ObservedAt = now.AddMinutes(-5),
                UpdatedAt = now.AddMinutes(-5),
            });
        }
    }

    private static void Check(bool ok, string message, List<string> problems)
    {
        if (!ok)
        {
            problems.Add(message);
        }
    }

    private sealed class Box
    {
        public double Left { get; set; }

        public double Right { get; set; }

        public double Width { get; set; }
    }

    private sealed class Probed
    {
        public double Overflow { get; set; }

        public bool CssLoaded { get; set; }

        public double TileBorder { get; set; }

        public string TileFill { get; set; } = string.Empty;

        public double Viewport { get; set; }

        public List<Box?> Tiles { get; set; } = [];

        public string Active { get; set; } = string.Empty;

        public List<string> Stores { get; set; } = [];

        public bool HasChart { get; set; }

        public int Metrics { get; set; }

        public string DeadLetters { get; set; } = string.Empty;

        public string DeadLettersHref { get; set; } = string.Empty;

        public bool Sandbox { get; set; }

        public string Note { get; set; } = string.Empty;
    }
}
