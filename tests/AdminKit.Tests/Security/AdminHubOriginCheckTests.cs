using AdminKit.Security;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Tests.Security;

public sealed class AdminHubOriginCheckTests
{
    [Theory]
    [InlineData("POST", "https://admin.example.com", null, true)]
    [InlineData("POST", "https://ADMIN.example.com", null, true)]
    [InlineData("POST", null, null, false)]
    [InlineData("POST", "null", null, false)]
    [InlineData("POST", "https://app.example.com", null, false)]
    [InlineData("POST", "https://admin.example.com:8443", null, false)]
    [InlineData("POST", "http://admin.example.com", null, false)]
    [InlineData("POST", "https://admin.example.com/", null, false)]
    [InlineData("GET", null, null, true)]
    [InlineData("GET", null, "same-origin", true)]
    [InlineData("GET", null, "same-site", false)]
    [InlineData("GET", null, "cross-site", false)]
    [InlineData("GET", null, "none", false)]
    [InlineData("GET", "https://admin.example.com", "same-origin", true)]
    [InlineData("GET", "https://app.example.com", null, false)]
    [InlineData("HEAD", null, null, true)]
    public void Hub_request_rules(string method, string? origin, string? fetchSite, bool allowed) =>
        Assert.Equal(allowed, AdminHubOriginCheck.IsAllowed(Request(method, origin, fetchSite), isWebSocket: false));

    [Theory]
    [InlineData(null, false)]
    [InlineData("https://app.example.com", false)]
    [InlineData("https://admin.example.com", true)]
    public void A_websocket_upgrade_needs_the_own_origin(string? origin, bool allowed)
    {
        Assert.Equal(allowed, AdminHubOriginCheck.IsAllowed(Request("GET", origin, null), isWebSocket: true));

        var byHeader = Request("GET", origin, null);
        byHeader.Headers.Upgrade = "websocket";
        Assert.Equal(allowed, AdminHubOriginCheck.IsAllowed(byHeader, isWebSocket: false));
    }

    [Fact]
    public void A_non_default_port_is_part_of_the_origin()
    {
        var request = Request("POST", "https://admin.example.com:8443", null);
        request.Host = new HostString("admin.example.com:8443");

        Assert.True(AdminHubOriginCheck.IsAllowed(request, isWebSocket: false));
    }

    [Fact]
    public async Task Only_hub_paths_are_checked()
    {
        var called = 0;
        Task Next(HttpContext _)
        {
            called++;
            return Task.CompletedTask;
        }

        var page = new DefaultHttpContext();
        page.Request.Method = "POST";
        page.Request.Path = "/login";
        await AdminHubOriginCheck.InvokeAsync(page, Next);

        var hub = new DefaultHttpContext();
        hub.Request.Method = "POST";
        hub.Request.Path = "/_blazor/negotiate";
        await AdminHubOriginCheck.InvokeAsync(hub, Next);

        Assert.Equal(1, called);
        Assert.Equal(StatusCodes.Status403Forbidden, hub.Response.StatusCode);
    }

    private static HttpRequest Request(string method, string? origin, string? fetchSite)
    {
        var context = new DefaultHttpContext();
        var request = context.Request;
        request.Method = method;
        request.Scheme = "https";
        request.Host = new HostString("admin.example.com");
        request.Path = "/_blazor";
        if (origin is not null)
        {
            request.Headers.Origin = origin;
        }

        if (fetchSite is not null)
        {
            request.Headers["Sec-Fetch-Site"] = fetchSite;
        }

        return request;
    }
}
