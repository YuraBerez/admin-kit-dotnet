using Microsoft.AspNetCore.Http;

namespace AdminKit.Security;

/// <summary>
/// The <c>Origin</c> check of the admin hub (<c>/_blazor</c>), before authentication. A same-site
/// page on another origin sends the <c>SameSite=Strict</c> cookie, so the cookie alone does not
/// stop it. "Own origin" is the request's own scheme, host and port.
/// <list type="bullet">
/// <item>WebSocket upgrade and every request that is not GET or HEAD: <c>Origin</c> must be the own origin.</item>
/// <item>GET or HEAD with <c>Origin</c>: it must be the own origin.</item>
/// <item>GET or HEAD without <c>Origin</c> (a browser sends none on a same-origin GET, so long
/// polling and server-sent events work): refused only when <c>Sec-Fetch-Site</c> is present and is
/// not <c>same-origin</c>.</item>
/// </list>
/// </summary>
internal static class AdminHubOriginCheck
{
    public static Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (!context.Request.Path.StartsWithSegments(AdminCookieEvents.HubPath, StringComparison.OrdinalIgnoreCase) || IsAllowed(context.Request, context.WebSockets.IsWebSocketRequest))
        {
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    /// <summary>The rules above for one hub request.</summary>
    public static bool IsAllowed(HttpRequest request, bool isWebSocket)
    {
        ArgumentNullException.ThrowIfNull(request);
        var origins = request.Headers.Origin;
        var hasOrigin = origins.Count > 0;
        var ownOrigin = hasOrigin && origins.Count == 1 && IsOwnOrigin(request, origins[0]);

        var isUpgrade = isWebSocket || request.Headers.Upgrade.Any(v => string.Equals(v, "websocket", StringComparison.OrdinalIgnoreCase));
        if (isUpgrade || (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)))
        {
            return ownOrigin;
        }

        if (hasOrigin)
        {
            return ownOrigin;
        }

        var fetchSite = request.Headers["Sec-Fetch-Site"];
        return fetchSite.Count == 0 || (fetchSite.Count == 1 && string.Equals(fetchSite[0], "same-origin", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsOwnOrigin(HttpRequest request, string? origin)
    {
        if (string.IsNullOrEmpty(origin) || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.AbsolutePath != "/" || origin.EndsWith('/'))
        {
            return false;
        }

        var own = request.Scheme + "://" + request.Host.ToUriComponent();
        return Uri.TryCreate(own, UriKind.Absolute, out var ownUri)
            && string.Equals(uri.Scheme, ownUri.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.Host, ownUri.Host, StringComparison.OrdinalIgnoreCase)
            && uri.Port == ownUri.Port;
    }
}
