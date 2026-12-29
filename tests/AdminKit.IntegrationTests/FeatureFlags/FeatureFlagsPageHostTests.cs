using System.Net;
using System.Net.Sockets;
using AdminKit.FeatureFlags.Pages;
using AdminKit.IntegrationTests.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Shell;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.FeatureFlags;

/// <summary>
/// The feature flags page in a real host: the deny matrix (FF10, FF11), the controls that the
/// permissions allow, and, in a browser (Chromium), a change through the circuit, its audit entry and
/// the style of the page at 360 and 1280 pixels (FF24).
/// </summary>
public sealed class FeatureFlagsPageHostTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string View = "flags.view";
    private const string Manage = "flags.manage";

    private static readonly IReadOnlyDictionary<string, string?> FlagsOn = new Dictionary<string, string?> { ["AdminKit:FeatureFlags"] = "true" };

    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    // Returns the style problems of the page; an empty list is a pass.
    private const string StyleProblems = """
        () => {
          const problems = [];
          const transparent = c => c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c);
          const sheets = [...document.styleSheets].map(s => (s.href || '').split('?')[0]);
          if (!sheets.some(h => /\/adminkit(\.\w+)?\.css$/.test(h))) problems.push('adminkit.css is not loaded');
          if (!sheets.some(h => /\/MudBlazor\.min(\.\w+)?\.css$/.test(h))) problems.push('MudBlazor.min.css is not loaded');
          const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility === 'visible'; };
          const background = el => { let e = el; while (e) { const c = getComputedStyle(e).backgroundColor; if (!transparent(c)) return c; e = e.parentElement; } return 'rgb(255, 255, 255)'; };
          const page = document.querySelector('.adminkit-page');
          if (!page) return problems.concat('no .adminkit-page');
          for (const input of [...page.querySelectorAll('.mud-input')].filter(visible)) {
            const id = 'input ' + (input.closest('[class*="adminkit-flags-"]')?.className.match(/adminkit-flags-[\w-]+/)?.[0] || '');
            const outline = input.querySelector('.mud-input-outlined-border');
            if (!outline) { problems.push(id + ': not outlined'); continue; }
            const s = getComputedStyle(outline);
            if (parseFloat(s.borderTopWidth) < 1 || transparent(s.borderTopColor) || s.borderTopColor === background(input)) problems.push(id + ': no visible border');
          }
          const buttons = [...page.querySelectorAll('.mud-button-root:not(.mud-icon-button)')].filter(visible);
          for (const button of buttons) {
            const s = getComputedStyle(button);
            const id = 'button "' + button.textContent.trim() + '"';
            const border = parseFloat(s.borderTopWidth) >= 1 && s.borderTopStyle !== 'none' && !transparent(s.borderTopColor) && s.borderTopColor !== background(button.parentElement);
            const fill = !transparent(s.backgroundColor) && s.backgroundColor !== background(button.parentElement);
            // A quiet button (Cancel) is text only by design: its text must still stand out from the surface.
            if (button.classList.contains('adminkit-button-quiet')) {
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

    // FF10, FF11: the page needs flags.view; the matrix also fails for a page of the registry without a case.
    [Fact]
    public async Task The_flags_page_denies_without_flags_view_and_opens_with_it()
    {
        // The same host as the core matrix (test module, user stores, billing, entities) plus the flags module.
        var db = await MigratedDatabaseAsync();
        var extra = new Dictionary<string, string?>(DenyMatrixTests.UserStoresAndBilling) { ["AdminKit:FeatureFlags"] = "true" };
        await using var host = PipelineHost.Create("jwt", connectionString: db, testModule: true, mfa: AdminMfaPolicy.SensitivePermissionsOnly, extra: extra);
        DenyCase[] cases = [.. DenyMatrixTests.Cases, new(typeof(FlagsPage), "/flags")];

        await AdminDenyMatrix.RunAsync(host, db, cases);
    }

    [Fact]
    public async Task The_controls_follow_flags_manage_and_the_session_does_not_hide_them()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, mfa: AdminMfaPolicy.SensitivePermissionsOnly, extra: FlagsOn);
        using var client = host.Client();
        var manager = await RoleRows.AdminWithAsync(db, View, Manage);

        var managed = await BodyAsync(client, host.AdminCookie(manager, mfa: true));
        var noMfa = await BodyAsync(client, host.AdminCookie(manager, mfa: false));

        // No MFA session: the controls show, and the step-up link comes when one is used.
        Assert.Contains("adminkit-flags-group", managed, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-flags-step-up", managed, StringComparison.Ordinal);
        Assert.Contains("adminkit-flags-group", noMfa, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-flags-step-up", noMfa, StringComparison.Ordinal);
    }

    // FF10 on the circuit: AdminDataTable loads its rows after the first render, so the Edit buttons of the rows are
    // there only in a browser. A view-only admin has none; a manager has them, on the static and the dynamic keys.
    [Fact]
    public async Task The_row_buttons_on_the_circuit_follow_flags_manage()
    {
        var port = CircuitBrowser.FreePort();
        var origin = "http://localhost:" + port;
        await using var host = await SignInHost.CreateAsync(postgres, extra: FlagsOn.ToDictionary(p => p.Key, p => p.Value), kestrel: true, kestrelPort: port);
        await Sql.ExecAsync(host.Database, """
            INSERT INTO admin.feature_flag_overrides (key, kind, value_schema, value_type, value, reason, updated_at, updated_by, version)
            VALUES ('RemoteConfig:Promo', 'dynamic', CAST('{"type":"string","public":true}' AS jsonb), 'string', 'Hello', 'test', now(), 'system:test', 1)
            """);
        var (playwright, browser) = await CircuitBrowser.LaunchAsync();
        using var _ = playwright;
        await using var __ = browser;
        var viewer = await CircuitBrowser.SignedInPageAsync(browser, origin, host, "viewer@example.com", View);
        var manager = await CircuitBrowser.SignedInPageAsync(browser, origin, host, "manager@example.com");

        foreach (var page in new[] { viewer, manager })
        {
            await page.GotoAsync(origin + "/admin/flags");
            await page.Locator("[data-flag-key='Checkout:NewFlow']").First.WaitForAsync();
            await page.Locator("[data-flag-key='RemoteConfig:Promo']").First.WaitForAsync();
        }

        string[] buttons = ["[data-action='flags-edit']", "[data-action='flags-edit-schema']", "[data-action='flags-delete']", "[data-action='flags-new-key']"];
        foreach (var button in buttons)
        {
            Assert.Equal(0, await viewer.Locator(button).CountAsync());
            Assert.True(await manager.Locator(button).CountAsync() > 0, button);
        }

        Assert.Equal(1, await manager.Locator("[data-flag-key='Checkout:NewFlow'] [data-action='flags-edit']").CountAsync());
    }

    [Fact]
    public async Task The_menu_item_shows_only_with_flags_view()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, extra: FlagsOn);
        using var client = host.Client();
        var viewer = await RoleRows.AdminWithAsync(db, View);
        var other = await RoleRows.AdminWithAsync(db, "audit.view");

        using var with = await client.GetAsync("/admin/", host.AdminCookie(viewer, mfa: true));
        using var without = await client.GetAsync("/admin/", host.AdminCookie(other, mfa: true));

        Assert.Contains("href=\"flags\"", await with.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"flags\"", await without.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // FF2, FF9, FF24
    [Fact]
    public async Task A_change_through_the_circuit_is_applied_audited_and_the_page_is_styled()
    {
        Assert.Equal(0, Install.Value);
        var port = FreePort();
        var origin = "http://localhost:" + port;
        await using var host = await SignInHost.CreateAsync(postgres, extra: FlagsOn.ToDictionary(p => p.Key, p => p.Value), kestrel: true, kestrelPort: port);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await SignInAsync(page, origin, host, secret);

        await page.GotoAsync(origin + "/admin/flags");
        await page.Locator("tbody tr").First.WaitForAsync();
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await AssertStyledAsync(page, "list");
        Assert.Null(host.Factory.Services.GetRequiredService<IConfiguration>()["Checkout:NewFlow"]);

        await page.Locator("[data-flag-key='Checkout:NewFlow'] [data-action='flags-edit']").ClickAsync();
        await page.Locator(".adminkit-flags-panel").WaitForAsync();
        await AssertStyledAsync(page, "change panel");
        await page.Locator(".adminkit-flags-switch").ClickAsync();
        await page.FillAsync(".adminkit-flags-reason textarea", "Launch the new checkout");
        await page.ClickAsync(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)");
        await page.Locator(".adminkit-flags-message").WaitForAsync(new LocatorWaitForOptions { Timeout = 15000 });

        Assert.Equal("true", host.Factory.Services.GetRequiredService<IConfiguration>()["Checkout:NewFlow"]);
        Assert.Equal("On", await page.Locator("[data-flag-key='Checkout:NewFlow'] .adminkit-flags-value").InnerTextAsync());
        Assert.Equal("Override", await page.Locator("[data-flag-key='Checkout:NewFlow'] .adminkit-flags-source").InnerTextAsync());
        await AssertStyledAsync(page, "saved");
        var audit = await host.ScalarAsync<string>(
            "SELECT string_agg(action || ':' || coalesce(target_id, '') || ':' || coalesce(reason, ''), ',') FROM admin.audit_entries WHERE action = 'flags.set'");
        Assert.Equal("flags.set:Checkout:NewFlow:Launch the new checkout", audit);

        // The rule: Search:Suggestions cannot go off while Checkout:NewFlow is on.
        await page.Locator("[data-flag-key='Search:Suggestions'] [data-action='flags-edit']").ClickAsync();
        await page.Locator(".adminkit-flags-switch").ClickAsync();
        await page.FillAsync(".adminkit-flags-reason textarea", "Try it");
        await page.ClickAsync(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)");
        await page.Locator(".adminkit-flags-panel-error").WaitForAsync();
        await AssertStyledAsync(page, "rule error");
        Assert.True(await page.Locator(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").IsDisabledAsync());
    }

    // FF10 for the dynamic keys: New key, Edit schema and Delete follow flags.manage; the MFA session does not hide them.
    [Fact]
    public async Task The_dynamic_controls_follow_flags_manage_and_the_session_does_not_hide_them()
    {
        var db = await MigratedDatabaseAsync();
        await Sql.ExecAsync(db, """
            INSERT INTO admin.feature_flag_overrides (key, kind, value_schema, value_type, value, reason, updated_at, updated_by, version)
            VALUES ('RemoteConfig:Promo', 'dynamic', CAST('{"type":"string","public":true}' AS jsonb), 'string', 'Hello', 'test', now(), 'system:test', 1)
            """);
        await using var host = PipelineHost.Create("jwt", connectionString: db, mfa: AdminMfaPolicy.SensitivePermissionsOnly, extra: FlagsOn);
        using var client = host.Client();
        var viewer = await RoleRows.AdminWithAsync(db, View);
        var manager = await RoleRows.AdminWithAsync(db, View, Manage);
        // The rows load after the first render, so the prerender holds the section and its New key button only.
        string[] controls = ["data-action=\"flags-new-key\""];

        var viewOnly = await BodyAsync(client, host.AdminCookie(viewer, mfa: true));
        var managed = await BodyAsync(client, host.AdminCookie(manager, mfa: true));
        var noMfa = await BodyAsync(client, host.AdminCookie(manager, mfa: false));

        Assert.Contains("Dynamic keys (RemoteConfig)", viewOnly, StringComparison.Ordinal);
        Assert.All(controls, c => Assert.DoesNotContain(c, viewOnly, StringComparison.Ordinal));
        Assert.All(controls, c => Assert.Contains(c, managed, StringComparison.Ordinal));
        Assert.All(controls, c => Assert.Contains(c, noMfa, StringComparison.Ordinal));
        Assert.DoesNotContain("adminkit-flags-step-up", noMfa, StringComparison.Ordinal);
    }

    // FF31, FF38, FF24: a dynamic key through the circuit: made, applied, audited, given by the endpoint, styled, and deleted.
    [Fact]
    public async Task A_dynamic_key_is_made_and_deleted_through_the_circuit_and_the_panels_are_styled()
    {
        Assert.Equal(0, Install.Value);
        var port = FreePort();
        var origin = "http://localhost:" + port;
        await using var host = await SignInHost.CreateAsync(postgres, extra: FlagsOn.ToDictionary(p => p.Key, p => p.Value), kestrel: true, kestrelPort: port);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await SignInAsync(page, origin, host, secret);
        await page.GotoAsync(origin + "/admin/flags");
        await page.Locator(".adminkit-flags-dynamic").WaitForAsync();
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await AssertStyledAsync(page, "dynamic section");

        await page.ClickAsync("[data-action='flags-new-key']");
        await page.Locator(".adminkit-flags-panel").WaitForAsync();
        await page.FillAsync(".adminkit-flags-name input", "Promo:Text");
        await page.FillAsync(".adminkit-flags-max-length input", "100");
        await page.FillAsync(".adminkit-flags-text textarea", "Spring sale");
        await page.FillAsync(".adminkit-flags-description-input input", "A promo text with a long description that the page must wrap and not overflow at 360 pixels");
        await page.Locator(".adminkit-flags-public-switch").ClickAsync();
        await page.FillAsync(".adminkit-flags-reason textarea", "Spring campaign");
        await AssertStyledAsync(page, "new key panel");
        await page.ClickAsync(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)");
        await page.Locator(".adminkit-flags-message").WaitForAsync(new LocatorWaitForOptions { Timeout = 15000 });

        Assert.Equal("Spring sale", host.Factory.Services.GetRequiredService<IConfiguration>()["RemoteConfig:Promo:Text"]);
        using (var client = new HttpClient())
        {
            var body = await client.GetStringAsync(origin + "/remote-config-open");
            Assert.Contains("\"RemoteConfig:Promo:Text\":\"Spring sale\"", body, StringComparison.Ordinal);
        }

        var audit = await host.ScalarAsync<string>(
            "SELECT string_agg(action || ':' || coalesce(target_id, '') || ':' || coalesce(reason, ''), ',') FROM admin.audit_entries WHERE action = 'flags.create'");
        Assert.Equal("flags.create:RemoteConfig:Promo:Text:Spring campaign", audit);
        Assert.Equal("Spring sale", await page.Locator("[data-flag-key='RemoteConfig:Promo:Text'] .adminkit-flags-value").InnerTextAsync());
        await AssertStyledAsync(page, "dynamic row");

        await page.Locator("[data-flag-key='RemoteConfig:Promo:Text'] [data-action='flags-delete']").ClickAsync();
        await page.Locator(".adminkit-flags-delete-public").WaitForAsync();
        await AssertStyledAsync(page, "delete panel");
        await page.FillAsync(".adminkit-flags-reason textarea", "Campaign over");
        await page.ClickAsync(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)");
        await page.Locator(".adminkit-flags-message").WaitForAsync(new LocatorWaitForOptions { Timeout = 15000 });

        Assert.Null(host.Factory.Services.GetRequiredService<IConfiguration>()["RemoteConfig:Promo:Text"]);
        Assert.Empty(await page.Locator(".adminkit-flags-dynamic-row").AllAsync());
        Assert.Equal("1", await host.ScalarAsync<string>("SELECT count(*)::text FROM admin.audit_entries WHERE action = 'flags.delete'"));
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }

    private static async Task<string> BodyAsync(HttpClient client, string cookie)
    {
        using var response = await client.GetAsync("/admin/flags", cookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task SignInAsync(IPage page, string origin, SignInHost host, byte[] secret)
    {
        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await page.FillAsync("#adminkit-code", host.Code(secret));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");
    }

    private static async Task AssertStyledAsync(IPage page, string state)
    {
        var problems = new List<string>();
        foreach (var width in new[] { 360, 1280 })
        {
            await page.SetViewportSizeAsync(width, 800);
            await page.WaitForTimeoutAsync(500);
            var found = await page.EvaluateAsync<string[]>(StyleProblems);
            problems.AddRange(found.Select(p => $"{width}px: {p}"));
        }

        Assert.True(problems.Count == 0, $"{state}: {string.Join(" | ", problems)}");
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
