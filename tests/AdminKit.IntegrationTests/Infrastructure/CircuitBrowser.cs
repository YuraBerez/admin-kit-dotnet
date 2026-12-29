using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>
/// A browser on a real server (<see cref="SignInHost"/> with Kestrel), so a page runs on its circuit and its
/// table rows and buttons are the ones the admin sees. Used where a check needs the rows, which load after the first render.
/// </summary>
internal static class CircuitBrowser
{
    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    public static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Installs Chromium once and starts it.</summary>
    public static async Task<(IPlaywright Playwright, IBrowser Browser)> LaunchAsync()
    {
        Assert.Equal(0, Install.Value);
        var playwright = await Playwright.CreateAsync();
        return (playwright, await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true }));
    }

    /// <summary>
    /// A page of a new browser context with an admin signed in (password and TOTP). With no <paramref name="permissions"/>
    /// the admin is a super admin; otherwise the admin holds one custom role with exactly these permissions.
    /// </summary>
    public static async Task<IPage> SignedInPageAsync(IBrowser browser, string origin, SignInHost host, string email, params string[] permissions)
    {
        var id = await host.CreateAdminAsync(email);
        if (permissions.Length > 0)
        {
            await Sql.ExecAsync(host.Database, "DELETE FROM admin.admin_roles WHERE admin_id = @p0", id);
            await RoleRows.AssignAsync(host.Database, id, await RoleRows.CreateCustomAsync(host.Database, permissions));
        }

        var secret = await host.EnableTotpAsync(id);
        var page = await (await browser.NewContextAsync()).NewPageAsync();
        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", email);
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await page.FillAsync("#adminkit-code", host.Code(secret));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");
        return page;
    }
}
