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
}
