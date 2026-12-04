using AdminKit.Security;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Tests.Security;

public sealed class AdminFetchMetadataTests
{
    [Theory]
    // An old browser or a non-browser client sends no fetch metadata.
    [InlineData("GET", null, null, null, true)]
    [InlineData("POST", null, null, null, true)]
    // The admin's own pages, scripts, forms and fetches.
    [InlineData("GET", "same-origin", "cors", "empty", true)]
    [InlineData("POST", "same-origin", "navigate", "document", true)]
    [InlineData("GET", "SAME-ORIGIN", "no-cors", "script", true)]
    // Top-level navigations (a link, a bookmark, the address bar) are allowed from anywhere.
    [InlineData("GET", "none", "navigate", "document", true)]
    [InlineData("GET", "same-site", "navigate", "document", true)]
    [InlineData("GET", "cross-site", "navigate", "document", true)]
    [InlineData("HEAD", "same-site", "navigate", "document", true)]
    // A page of another origin cannot use the session in the background.
    [InlineData("GET", "same-site", "no-cors", "image", false)]
    [InlineData("GET", "same-site", "cors", "empty", false)]
    [InlineData("GET", "same-site", "no-cors", "script", false)]
    [InlineData("GET", "cross-site", "no-cors", "image", false)]
    [InlineData("GET", "none", "no-cors", "empty", false)]
    // A frame is not a top-level navigation (frame-ancestors only stops the render, not the request).
    [InlineData("GET", "same-site", "navigate", "iframe", false)]
    [InlineData("GET", "same-site", "navigate", "frame", false)]
    // A navigation that posts a form of another origin.
    [InlineData("POST", "same-site", "navigate", "document", false)]
    [InlineData("POST", "cross-site", "navigate", "document", false)]
    // Headers that are not complete.
    [InlineData("GET", "same-site", null, null, false)]
    [InlineData("GET", "same-site", "navigate", null, false)]
    [InlineData("GET", "something-new", "navigate", "image", false)]
    public void Request_rules(string method, string? site, string? mode, string? dest, bool allowed) =>
        Assert.Equal(allowed, AdminFetchMetadata.IsAllowed(Request(method, site, mode, dest)));

    [Fact]
    public void Two_values_of_one_header_are_refused()
    {
        var request = Request("GET", "same-origin", "cors", "empty");
        request.Headers.Append("Sec-Fetch-Site", "same-site");

        Assert.False(AdminFetchMetadata.IsAllowed(request));
        Assert.False(AdminFetchMetadata.MayRenewSession(request));
    }

    [Theory]
    [InlineData(null, null, null, true)]
    [InlineData("same-origin", "cors", "empty", true)]
    [InlineData("none", "navigate", "document", true)]
    // A navigation from another origin is signed in, but it does not extend the session.
    [InlineData("same-site", "navigate", "document", false)]
    [InlineData("cross-site", "navigate", "document", false)]
    [InlineData("same-site", "no-cors", "image", false)]
    public void Only_the_own_origin_and_the_user_renew_the_session(string? site, string? mode, string? dest, bool renews) =>
        Assert.Equal(renews, AdminFetchMetadata.MayRenewSession(Request("GET", site, mode, dest)));

    private static HttpRequest Request(string method, string? site, string? mode, string? dest)
    {
        var request = new DefaultHttpContext().Request;
        request.Method = method;
        Set(request, "Sec-Fetch-Site", site);
        Set(request, "Sec-Fetch-Mode", mode);
        Set(request, "Sec-Fetch-Dest", dest);
        return request;
    }

    private static void Set(HttpRequest request, string name, string? value)
    {
        if (value is not null)
        {
            request.Headers[name] = value;
        }
    }
}
