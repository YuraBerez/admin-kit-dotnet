using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.TestModule;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// The user list, the user page and the audit log on the data kit, in a real browser, in light and dark mode at
/// 360 and 1280 pixels: the stylesheet loads, inputs and buttons have a visible border or background, there is no
/// horizontal scroll (also with a long ID, a long reason and a long JSON line), the status shows an icon and a text,
/// the selection shows its count, the edit form says why Save is off and asks before it saves, and the audit
/// detail takes the focus when it opens. The store of the users sees the acting admin and the request IP from the circuit.
/// </summary>
// One at a time: the two heaviest browser tests starve each other of CPU on a small runner and time out.
[Collection("browser-kit")]
public sealed class ShellUsersAuditStyleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private const string LongId = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private const string Overflow = "() => document.documentElement.scrollWidth - document.documentElement.clientWidth";

    [Fact]
    public async Task The_user_and_audit_pages_are_usable_in_both_modes_and_both_widths()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:TestModule"] = "true", ["AdminKit:UserStores"] = "true" },
            kestrel: true);
        var adminId = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(adminId);
        await host.ExecuteAsync($$"""
            SET session_replication_role = replica;
            INSERT INTO admin.audit_entries (occurred_at, actor_kind, actor_id, actor_name, action, module, target_type, target_id, outcome, correlation_id, reason, before, after)
            VALUES (now(), 'admin', '{{adminId}}', 'Owner', 'users.customer.edit', 'users', 'customer', '{{LongId}}', 'succeeded', 'corr-1',
              '{{new string('r', 400)}}', '{"note":"{{new string('x', 300)}}"}', '{"note":"short"}');
            """);
        var address = host.Factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var origin = "http://localhost:" + new Uri(address).Port;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();

        // The page asks before it is left with unsaved changes (beforeunload): accept it in the test.
        page.Dialog += async (_, dialog) => await dialog.AcceptAsync();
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
                await CheckListAsync(page, origin, problems, where);
                await CheckDetailAsync(page, origin, problems, where);
                await CheckAuditAsync(page, origin, problems, where);
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        // The store of a user type is called from the circuit, with the acting admin and the request IP.
        var data = host.Factory.Services.GetRequiredService<FakeUserData>();
        var call = data.Calls.First(c => c.Operation == "search" && c.Type == "customer");
        Assert.Equal(adminId.ToString(), call.ActorId);
        Assert.True(call.RemoteIp is { } ip && System.Net.IPAddress.IsLoopback(ip), "the store sees the IP of the browser (a loopback address here)");
        Assert.DoesNotContain(data.Calls, c => c.Type == "partner");
        Assert.Equal(data.Created, data.Disposed);
    }

    [Fact]
    public async Task A_store_failure_shows_the_error_state_with_a_reference_and_no_exception_text()
    {
        Assert.Equal(0, Install.Value);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:TestModule"] = "true", ["AdminKit:UserStores"] = "true" },
            kestrel: true);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        var data = host.Factory.Services.GetRequiredService<FakeUserData>();
        data.Throw = new InvalidOperationException("store down");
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

        await page.GotoAsync(origin + "/admin/users/customer");
        await page.Locator("[data-users=list] .adminkit-state-error").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });

        var text = await page.Locator("[data-users=list] .adminkit-state-error").TextContentAsync();
        Assert.DoesNotContain("store down", text, StringComparison.Ordinal);
        Assert.Contains("Reference", text, StringComparison.Ordinal);
        Assert.Equal(0, await page.Locator("[data-users=list] tbody tr").CountAsync());
    }

    private static async Task OpenAsync(IPage page, string origin, string path, string ready)
    {
        await page.GotoAsync(origin + "/admin/" + path);
        await page.Locator(ready).First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });

        // A click while the page is only prerendered does nothing once the circuit takes over: wait for the circuit.
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForTimeoutAsync(500);
    }

    private static async Task<string> BorderAsync(ILocator locator) =>
        await locator.First.EvaluateAsync<string>("el => { const s = getComputedStyle(el); return s.borderTopStyle + ' ' + s.borderTopWidth; }");

    private static async Task CheckCommonAsync(IPage page, List<string> problems, string where)
    {
        if (!await page.EvaluateAsync<bool>("() => [...document.styleSheets].some(s => /adminkit(\\.\\w+)?\\.css/.test(s.href || ''))"))
        {
            problems.Add($"{where}: adminkit.css is not loaded");
        }

        var overflow = await page.EvaluateAsync<int>(Overflow);
        if (overflow > 0)
        {
            problems.Add($"{where}: horizontal overflow of {overflow} px");
        }
    }

    private static async Task CheckListAsync(IPage page, string origin, List<string> problems, string where)
    {
        const string list = "[data-users=list]";
        await OpenAsync(page, origin, "users/customer", list + " tbody tr");
        where += " users";
        await CheckCommonAsync(page, problems, where);

        var search = await BorderAsync(page.Locator(".adminkit-users-search .mud-input-outlined-border"));
        if (search.StartsWith("none", StringComparison.Ordinal) || search.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the search box has no visible border ({search})");
        }

        if (await page.Locator(list + " tbody tr").CountAsync() != 2)
        {
            problems.Add($"{where}: the list has not 2 rows");
        }

        if (await page.Locator("a.adminkit-user-link[href='users/customer/details?id=c%2F2%2Bx']").CountAsync() != 1 || await page.Locator("text=Pat Partner").CountAsync() != 0)
        {
            problems.Add($"{where}: the links or the type scope are wrong");
        }

        var chip = await page.Locator(list + " .adminkit-status-chip").First.EvaluateAsync<string>("el => el.querySelector('svg') ? el.textContent.trim() : ''");
        if (string.IsNullOrEmpty(chip))
        {
            problems.Add($"{where}: the status chip has no icon or no text");
        }

        if (await page.Locator(list + " thead th[aria-sort]").CountAsync() == 0)
        {
            problems.Add($"{where}: no sort header has aria-sort");
        }

        if (await page.Locator("nav.adminkit-pager").CountAsync() != 1)
        {
            problems.Add($"{where}: the pager is not a nav landmark");
        }

        // Row actions: one bar for each row; the selection shows its count and the bulk bar.
        if (await page.Locator(list + " td.adminkit-col-actions [data-adminkit-action]").CountAsync() == 0)
        {
            problems.Add($"{where}: no row actions");
        }

        await page.Locator(".adminkit-users-select-all input").CheckAsync();
        await page.Locator(".adminkit-users-selected:has-text('2 selected on this page')").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await page.Locator(".adminkit-users-bulk [data-adminkit-action]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await page.Locator(list + " td.adminkit-col-actions [data-adminkit-action='users.customer.block']").First.ClickAsync();
        await page.Locator(list + " .adminkit-action-confirm").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await CheckCommonAsync(page, problems, where + " (confirm in a row)");

        // A filter that matches nobody says so and offers to clear the filters.
        await page.GotoAsync(origin + "/admin/users/customer?f.plan=pro&status=blocked");
        await page.Locator(list + " .adminkit-state-empty").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
        if (await page.Locator("[data-users-clear]").CountAsync() != 1)
        {
            problems.Add($"{where}: no clear filters button");
        }

        await CheckCommonAsync(page, problems, where + " (no match)");
    }

    private static async Task CheckDetailAsync(IPage page, string origin, List<string> problems, string where)
    {
        await OpenAsync(page, origin, "users/customer/details?id=c-1", ".adminkit-user-header");
        where += " user";
        await CheckCommonAsync(page, problems, where);

        if (await page.Locator(".adminkit-user-header .adminkit-id-text").CountAsync() != 1)
        {
            problems.Add($"{where}: no user ID row");
        }

        if (await page.Locator(".adminkit-user-header th[scope=row]").CountAsync() < 4)
        {
            problems.Add($"{where}: the row headers have no scope");
        }

        await page.Locator("[data-user-button=edit]").ClickAsync();
        await page.Locator(".adminkit-user-edit-form").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        var reason = await page.Locator(".adminkit-form-actions-reason").TextContentAsync();
        if (reason?.Trim() != "No changes yet.")
        {
            problems.Add($"{where}: Save does not say why it is off ('{reason}')");
        }

        var input = await BorderAsync(page.Locator(".adminkit-user-edit-form .mud-input-outlined-border"));
        if (input.StartsWith("none", StringComparison.Ordinal) || input.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: an input has no visible border ({input})");
        }

        await page.Locator(".adminkit-user-input-score input").FillAsync("9");
        await page.Locator(".adminkit-user-edit-form .adminkit-button-primary:not([disabled])").ClickAsync();
        await page.Locator(".adminkit-confirm-message").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        if (!(await page.Locator(".adminkit-confirm-message").TextContentAsync() ?? string.Empty).Contains("Score", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the save confirm does not name the field");
        }

        await CheckCommonAsync(page, problems, where + " (confirm dialog)");
        await page.Locator(".mud-dialog .adminkit-button-quiet").ClickAsync();
        await CheckCommonAsync(page, problems, where + " (edit)");

        // Leaving with a typed change asks first.
        await page.Locator("[data-user-button=back]").ClickAsync();
        await page.Locator(".adminkit-confirm-message").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await page.Locator(".mud-dialog .adminkit-button-quiet").ClickAsync();
        if (!page.Url.Contains("details", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the page was left with unsaved changes");
        }
    }

    private static async Task CheckAuditAsync(IPage page, string origin, List<string> problems, string where)
    {
        await OpenAsync(page, origin, "audit", "[data-audit=table] tbody tr");
        where += " audit";
        await CheckCommonAsync(page, problems, where);

        var from = await BorderAsync(page.Locator(".adminkit-audit-from .mud-input-outlined-border"));
        if (from.StartsWith("none", StringComparison.Ordinal) || from.EndsWith(" 0px", StringComparison.Ordinal))
        {
            problems.Add($"{where}: the time filter has no visible border ({from})");
        }

        // Enter in a text filter applies the filters.
        await page.Locator(".adminkit-audit-more > summary").ClickAsync();
        await page.Locator(".adminkit-audit-action input").FillAsync("users.customer.edit");
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForURLAsync(url => url.Contains("action=users.customer.edit", StringComparison.Ordinal), new PageWaitForURLOptions { Timeout = 10000 });
        await page.Locator("[data-audit=table] tbody tr").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });

        await page.Locator("[data-audit=table] tbody tr a").First.ClickAsync();
        await page.Locator(".adminkit-audit-detail .adminkit-audit-json").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 10000 });
        var focused = await page.EvaluateAsync<bool>("() => document.activeElement && document.activeElement.classList.contains('adminkit-audit-detail')");
        if (!focused)
        {
            problems.Add($"{where}: the detail did not take the focus");
        }

        var scrolls = await page.Locator(".adminkit-audit-before").EvaluateAsync<bool>("el => el.scrollHeight <= el.clientHeight + 1 || getComputedStyle(el).overflowY === 'auto'");
        if (!scrolls)
        {
            problems.Add($"{where}: the JSON box has no scroll");
        }

        if (await page.Locator("[data-audit=table] tbody a[aria-current=true]").CountAsync() != 1)
        {
            problems.Add($"{where}: the open row is not marked");
        }

        if (await page.Locator(".adminkit-audit-detail .adminkit-id-text").CountAsync() == 0)
        {
            problems.Add($"{where}: the IDs are not short IDs");
        }

        await CheckCommonAsync(page, problems, where + " (detail)");
    }
}
