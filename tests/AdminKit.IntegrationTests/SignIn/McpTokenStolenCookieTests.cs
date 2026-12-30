using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>
/// ADR-0024, stolen session: a second browser with only a copy of the admin cookie opens the token dialog on its own
/// circuit. Without the code it cannot submit, a wrong code gives no token, and after "sign out everywhere" the copied
/// cookie gets "session ended" with no counted attempt, so it cannot lock the real admin out.
/// </summary>
[Collection("browser-kit")]
public sealed class McpTokenStolenCookieTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_copied_cookie_gets_no_token_without_the_code_and_counts_no_attempt_after_sign_out_everywhere()
    {
        await using var host = await SignInHost.CreateAsync(postgres, extra: new Dictionary<string, string?> { ["AdminKit:Mcp"] = "true" }, kestrel: true);
        var owner = await host.CreateAdminAsync();
        var secret = await host.EnableTotpAsync(owner);
        var origin = await host.Factory.OriginAsync();
        var (playwright, browser) = await CircuitBrowser.LaunchAsync();
        using var _ = playwright;
        await using var __ = browser;

        var real = await (await browser.NewContextAsync()).NewPageAsync();
        await real.GotoAsync(origin + "/admin/login");
        await real.FillAsync("#adminkit-email", "owner@example.com");
        await real.FillAsync("#adminkit-password", SignInHost.Password);
        await real.ClickAsync("button[type=submit]");
        await real.WaitForURLAsync("**/admin/login/mfa**");
        await real.FillAsync("#adminkit-code", host.Code(secret));
        await real.ClickAsync("button[type=submit]");
        await real.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");

        // The thief has only the cookies, in a new browser context (a new circuit).
        var thiefContext = await browser.NewContextAsync();
        await thiefContext.AddCookiesAsync((await real.Context.CookiesAsync()).Select(c => new Cookie
        {
            Name = c.Name,
            Value = c.Value,
            Domain = c.Domain,
            Path = c.Path,
            Expires = c.Expires,
            HttpOnly = c.HttpOnly,
            Secure = c.Secure,
            SameSite = c.SameSite,
        }));
        var thief = await thiefContext.NewPageAsync();
        await OpenDialogAsync(thief, origin);
        await thief.FillAsync("input[data-mcp-field=name]", "stolen");

        Assert.True(await thief.Locator("[data-mcp-action=submit]").IsDisabledAsync());

        await thief.FillAsync("input[data-mcp-field=proof]", host.Code(secret, TimeSpan.FromMinutes(5)));
        await thief.ClickAsync("[data-mcp-action=submit]");
        var error = await thief.Locator("[data-mcp-error]").InnerTextAsync();

        Assert.Contains("not correct", error, StringComparison.Ordinal);
        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.mcp_tokens"));
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT access_failed_count FROM admin.admins WHERE id = '{owner}'"));

        // The real admin signs out everywhere: the copied cookie's open dialog now gets "session ended", and its
        // further guesses count no attempt.
        await host.ExecuteAsync($"UPDATE admin.admins SET security_stamp = 'after-sign-out-everywhere' WHERE id = '{owner}'");
        for (var i = 0; i < 6; i++)
        {
            await thief.FillAsync("input[data-mcp-field=proof]", host.Code(secret, TimeSpan.FromMinutes(5 + i)));
            await thief.ClickAsync("[data-mcp-action=submit]");
            await thief.Locator("[data-mcp-error]", new PageLocatorOptions { HasText = "session has ended" }).WaitForAsync();
        }

        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.mcp_tokens"));
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT access_failed_count FROM admin.admins WHERE id = '{owner}'"));
        Assert.Equal(0L, await host.ScalarAsync<long>($"SELECT count(*) FROM admin.admins WHERE id = '{owner}' AND lockout_end IS NOT NULL"));
    }

    private static async Task OpenDialogAsync(IPage page, string origin)
    {
        await page.GotoAsync(origin + "/admin/profile/sessions");
        await page.Locator("[data-mcp-section=own] [data-mcp-action=create]").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined", null, new PageWaitForFunctionOptions { Timeout = 30000 });
        await page.WaitForTimeoutAsync(500);
        await page.ClickAsync("[data-mcp-action=create]");
        await page.Locator(".adminkit-mcp-create input[data-mcp-field=proof]").WaitForAsync();
    }
}
