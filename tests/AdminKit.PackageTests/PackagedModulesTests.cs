using Microsoft.Playwright;
using Testcontainers.PostgreSql;

namespace AdminKit.PackageTests;

/// <summary>
/// The billing, quiz, identity, challenges and Mcp packages in a host that uses the packed packages (not project
/// references): each shipped page group loads with its stylesheets and kit components, and has no style
/// problem at 360 and 1280 pixels.
/// </summary>
public sealed class PackagedModulesTests(PackagedHost packages) : IClassFixture<PackagedHost>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task The_packed_billing_quiz_identity_challenges_and_mcp_pages_load_with_their_style()
    {
        Assert.Equal(0, Microsoft.Playwright.Program.Main(["install", "chromium"]));
        var dir = await packages.BuildModulesHostAsync("modules");
        var connection = _postgres.GetConnectionString();
        var passwordEnvironment = new Dictionary<string, string> { ["ADMINKIT_SUPERADMIN_PASSWORD"] = PackagedBrowser.Password };
        var migrate = await PackagedHost.RunCommandAsync(dir, connection, passwordEnvironment, "migrate");
        Assert.True(migrate.ExitCode == 0, migrate.Output);
        var create = await PackagedHost.RunCommandAsync(dir, connection, passwordEnvironment, "create-superadmin", "--email", "owner@example.com");
        Assert.True(create.ExitCode == 0, create.Output);

        var problems = await PackagedHost.RunHostAsync(dir, connection, new Dictionary<string, string>(), async origin =>
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            var page = await browser.NewPageAsync();
            await PackagedBrowser.SignInAsync(page, origin);
            var found = new List<string>();

            // Billing: the catalog (the version line shows after the load).
            await OpenAsync(page, origin + "/admin/billing/catalog", ".adminkit-billing-version");
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "billing catalog", KitProblems));
            await OpenAsync(page, origin + "/admin/billing/dead-letters", ".adminkit-billing-dead-letters, .adminkit-billing-not-set-up");
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "billing dead letters", KitProblems));

            // Identity: the users list of the Identity user type, with its seeded member.
            await OpenAsync(page, origin + "/admin/users/member", "[data-users=list] tbody tr");
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "identity users", KitProblems));

            // Quiz: the list, then the editor of a new draft (creating a draft opens its editor).
            await OpenAsync(page, origin + "/admin/adminkit_quiz", "[data-action=create]");
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "quiz list", KitProblems));
            await CreateDraftAsync(page, "quiz", "Onboarding", "onboarding");
            await page.Locator(".adminkit-quiz-status").WaitForAsync();
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "quiz editor", KitProblems));

            // Challenges: the same, and the create form also asks for the default locale.
            await OpenAsync(page, origin + "/admin/adminkit_challenges", "[data-action=create]");
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "challenges list", KitProblems));
            await CreateDraftAsync(page, "challenges", "Morning", "morning");
            await page.Locator(".adminkit-challenges-status").WaitForAsync();
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "challenges editor", KitProblems));

            // Mcp: the token section on the sessions page, then the create dialog.
            await OpenAsync(page, origin + "/admin/profile/sessions", "[data-mcp-section=own] [data-mcp-action=create]");
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "mcp tokens", KitProblems));
            await page.ClickAsync("[data-mcp-action=create]");
            await page.Locator(".adminkit-mcp-create input[data-mcp-field=name]").WaitForAsync();
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "mcp create dialog", KitProblems));
            return found;
        });

        Assert.True(problems.Count == 0, string.Join(" | ", problems));
    }

    private static async Task OpenAsync(IPage page, string url, string ready)
    {
        await page.GotoAsync(url);
        await page.Locator(ready).First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    }

    private static async Task CreateDraftAsync(IPage page, string module, string title, string key)
    {
        await page.ClickAsync("[data-action=create]");
        var form = $".adminkit-{module}-create";
        await page.FillAsync($"{form} .adminkit-{module}-new-title input", title);
        await page.FillAsync($"{form} .adminkit-{module}-new-key input", key);
        if (module == "challenges")
        {
            await page.FillAsync($"{form} .adminkit-challenges-new-locale input", "en");
        }

        await page.ClickAsync($"{form} .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)");
        await page.WaitForURLAsync($"**/adminkit_{module}/*");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    }

    // The page is a kit page (AdminPage) and every visible input is outlined with a visible border.
    private const string KitProblems = """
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
