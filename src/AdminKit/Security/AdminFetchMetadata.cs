using Microsoft.AspNetCore.Http;

namespace AdminKit.Security;

/// <summary>
/// The <c>Sec-Fetch-*</c> rules of the branch. The <c>SameSite=Strict</c> cookie goes with every
/// request of a same-site page on another origin (for example <c>app.example.com</c> against
/// <c>admin.example.com</c>), so such a page could use the session in the background and keep it
/// alive through the sliding renewal. A browser tells the origin of a request in
/// <c>Sec-Fetch-Site</c>; a request without it (an old browser, a client that is not a browser)
/// is not refused.
/// </summary>
internal static class AdminFetchMetadata
{
    private const string Site = "Sec-Fetch-Site";
    private const string Mode = "Sec-Fetch-Mode";
    private const string Dest = "Sec-Fetch-Dest";

    /// <summary>
    /// False for a request that <c>Sec-Fetch-Site</c> marks as not of the own origin, except a
    /// top-level navigation (GET or HEAD, <c>Sec-Fetch-Mode: navigate</c>, <c>Sec-Fetch-Dest:
    /// document</c>): a link or a bookmark to the admin keeps working. A frame, a form post, a
    /// script, an image or a fetch of another origin is refused.
    /// </summary>
    public static bool IsAllowed(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var site = request.Headers[Site];
        if (site.Count == 0 || Is(site, "same-origin"))
        {
            return true;
        }

        return (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            && site.Count == 1
            && Is(request.Headers[Mode], "navigate")
            && Is(request.Headers[Dest], "document");
    }

    /// <summary>
    /// True when the request may renew the session cookie: <c>Sec-Fetch-Site</c> is absent,
    /// <c>same-origin</c> or <c>none</c> (the user typed the address or used a bookmark). A
    /// navigation from another origin is signed in, but it does not extend the session.
    /// </summary>
    public static bool MayRenewSession(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var site = request.Headers[Site];
        return site.Count == 0 || Is(site, "same-origin") || Is(site, "none");
    }

    public static Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (IsAllowed(context.Request))
        {
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    private static bool Is(Microsoft.Extensions.Primitives.StringValues values, string expected) =>
        values.Count == 1 && string.Equals(values[0], expected, StringComparison.OrdinalIgnoreCase);
}
