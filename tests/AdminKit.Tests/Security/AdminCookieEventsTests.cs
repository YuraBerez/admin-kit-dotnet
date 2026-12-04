using AdminKit.Security;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Tests.Security;

public sealed class AdminCookieEventsTests
{
    [Theory]
    [InlineData("GET", "/users", false)]
    [InlineData("HEAD", "/users", false)]
    [InlineData("POST", "/users", true)]
    [InlineData("PUT", "/users", true)]
    [InlineData("GET", "/_blazor", true)]
    [InlineData("POST", "/_blazor/negotiate", true)]
    [InlineData("GET", "/_session/keepalive", true)]
    public void Hub_keep_alive_and_non_get_requests_get_a_status_code(string method, string path, bool statusCode)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;

        Assert.Equal(statusCode, AdminCookieEvents.NeedsStatusCode(context.Request));
    }

    [Theory]
    [InlineData("keepalive", null, true)]
    [InlineData("keepalive", "same-origin", true)]
    [InlineData("keepalive", "same-site", false)]
    [InlineData("keepalive", "cross-site", false)]
    [InlineData("keepalive", "none", false)]
    [InlineData(null, null, false)]
    [InlineData("1", null, false)]
    public void A_keep_alive_counts_only_with_the_header_from_the_own_origin(string? header, string? fetchSite, bool own)
    {
        var context = new DefaultHttpContext();
        if (header is not null)
        {
            context.Request.Headers[AdminCookieEvents.KeepAliveHeader] = header;
        }

        if (fetchSite is not null)
        {
            context.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        }

        Assert.Equal(own, AdminCookieEvents.IsOwnKeepAlive(context.Request));
    }
}
