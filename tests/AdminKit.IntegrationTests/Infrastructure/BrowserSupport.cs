using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>
/// What a browser test needs before its first navigation: a host that answers, a browser that reaches it
/// without a name lookup, and a navigation that survives a network change of the runner.
/// </summary>
internal static class BrowserSupport
{
    /// <summary>
    /// The origin for a browser: <c>localhost</c> (a browser treats it as a secure context, which the
    /// <c>__Secure-</c> cookie needs). Returns only after the host answers a request, so the first navigation
    /// cannot meet a server that is not listening yet.
    /// </summary>
    public static async Task<string> OriginAsync(this TestHostFactory factory)
    {
        var address = new Uri(factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var probe = new UriBuilder(address) { Host = "127.0.0.1", Path = "/admin/login" }.Uri;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            try
            {
                using var response = await http.GetAsync(probe);
                break;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }
        }

        return "http://localhost:" + address.Port;
    }

    /// <summary>
    /// Chromium that maps <c>localhost</c> to the IPv4 address of the test server (the server does not listen
    /// on IPv6), so a browser that tries <c>::1</c> first cannot meet a refused connection.
    /// </summary>
    public static Task<IBrowser> LaunchAsync(this IPlaywright playwright) =>
        playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, Args = ["--host-resolver-rules=MAP localhost 127.0.0.1"] });

    /// <summary>
    /// Opens a page. A GET changes nothing on the server, so a navigation that fails because the network of the
    /// runner changed under it (<c>ERR_NETWORK_CHANGED</c>) is made again. Any other failure is thrown at once.
    /// </summary>
    public static async Task<IResponse?> GotoWithRetryAsync(this IPage page, string url)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await page.GotoAsync(url);
            }
            catch (PlaywrightException e) when (attempt < 4 && e.Message.Contains("net::ERR_NETWORK_CHANGED", StringComparison.Ordinal))
            {
                // The connection was cut by a change of the network interface; the page did not load.
            }
        }
    }
}
