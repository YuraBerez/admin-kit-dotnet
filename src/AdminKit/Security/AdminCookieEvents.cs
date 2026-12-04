using AdminKit.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Security;

/// <summary>The session rules of the <c>AdminKit</c> cookie (validation, renewal and the 401 rule of the login challenge).</summary>
internal static class AdminCookieEvents
{
    /// <summary>The keep-alive endpoint, relative to the admin path base.</summary>
    public const string KeepAlivePath = "/_session/keepalive";

    /// <summary>
    /// The request header of the keep-alive. A page of another origin cannot send a custom header
    /// without a CORS preflight, which the admin never allows.
    /// </summary>
    public const string KeepAliveHeader = "X-AdminKit-Session";

    /// <summary>The Blazor hub, relative to the admin path base.</summary>
    public const string HubPath = "/_blazor";

    /// <summary>
    /// Runs <see cref="AdminSessionValidator"/>. A rejected session is signed out. A stamp check
    /// stores its time in the ticket and renews the cookie; the keep-alive always renews it (the
    /// claims, <see cref="AdminClaims.AuthTime"/> too, are copied unchanged).
    /// </summary>
    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        if (context.Principal is not { } principal)
        {
            context.RejectPrincipal();
            return;
        }

        // A request that the branch refuses (allowlist 404, Sec-Fetch-Site 403) gets no session
        // check and no renewal. When AdminKit is the host's implicit default scheme, the host's
        // authentication validates the cookie before the branch, so the branch steps would come
        // too late. The cookie itself stays (it is not deleted).
        if (http.RequestServices.GetService<AdminAccessFilter>() is { IsActive: true } filter && !filter.IsAllowed(http)
            || !AdminFetchMetadata.IsAllowed(http.Request))
        {
            context.RejectPrincipal();
            return;
        }

        var validator = http.RequestServices.GetRequiredService<AdminSessionValidator>();
        var check = await validator.ValidateAsync(principal, AdminClaims.GetChecked(context.Properties), http.RequestAborted).ConfigureAwait(false);
        if (!check.IsValid)
        {
            context.RejectPrincipal();
            DeleteCookie(context);
            return;
        }

        // Only a request of the admin itself (or of the user, Sec-Fetch-Site: none) renews the
        // cookie: else a same-site page on another origin, which gets the SameSite=Strict cookie,
        // could keep an unused session alive. So the handler's own sliding renewal is off
        // (AdminKitCookieSetup) and is done here.
        if (!AdminFetchMetadata.MayRenewSession(http.Request))
        {
            return;
        }

        if (check.CheckedAt is { } checkedAt)
        {
            AdminClaims.SetChecked(context.Properties, checkedAt);
            context.ShouldRenew = true;
        }

        if (AdminPath(http).Equals(KeepAlivePath, StringComparison.OrdinalIgnoreCase) && IsOwnKeepAlive(http.Request))
        {
            context.ShouldRenew = true;
        }

        if (IsSlidingRenewalDue(context.Properties, context.Options.TimeProvider ?? TimeProvider.System))
        {
            context.ShouldRenew = true;
        }
    }

    /// <summary>The sliding rule of the cookie handler: renew when less than half of the lifetime is left.</summary>
    public static bool IsSlidingRenewalDue(AuthenticationProperties properties, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(time);
        if (properties.IssuedUtc is not { } issued || properties.ExpiresUtc is not { } expires)
        {
            return false;
        }

        var now = time.GetUtcNow();
        return now - issued > expires - now;
    }

    /// <summary>
    /// True for a keep-alive that the admin page sent: it has <see cref="KeepAliveHeader"/>, and
    /// <c>Sec-Fetch-Site</c> is absent or <c>same-origin</c>. Only such a request renews the cookie,
    /// so a same-site page on another origin cannot keep a session alive through the keep-alive.
    /// </summary>
    public static bool IsOwnKeepAlive(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(request.Headers[KeepAliveHeader], "keepalive", StringComparison.Ordinal))
        {
            return false;
        }

        var fetchSite = request.Headers["Sec-Fetch-Site"];
        return fetchSite.Count == 0 || (fetchSite.Count == 1 && string.Equals(fetchSite[0], "same-origin", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The request path relative to the admin path base. The cookie is also validated before the
    /// branch, when AdminKit is the host's implicit default scheme; there the path has the prefix.
    /// </summary>
    public static PathString AdminPath(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (AdminKitBranch.IsAdminRequest(http))
        {
            return http.Request.Path;
        }

        var prefix = http.RequestServices.GetService<AdminKitPath>()?.Prefix;
        return prefix is not null && http.Request.Path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase, out var rest) ? rest : http.Request.Path;
    }

    // Not SignOutAsync: before the branch the handler would build the cookie path from the host's
    // path base. The admin cookie path is always {host PathBase}{prefix}.
    private static void DeleteCookie(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        var options = context.Options;
        var cookie = options.Cookie.Build(http);
        cookie.Path = AdminKitBranch.IsAdminRequest(http)
            ? AdminKitBranch.CanonicalPathBase(http).Value
            : http.Request.PathBase + http.RequestServices.GetService<AdminKitPath>()?.Prefix;
        options.CookieManager.DeleteCookie(http, options.Cookie.Name!, cookie);
    }

    public static Task RedirectToLoginAsync(RedirectContext<CookieAuthenticationOptions> context) =>
        Challenge(context, StatusCodes.Status401Unauthorized);

    /// <summary>
    /// True for a request that must get a status code and not a redirect: the hub (negotiate and
    /// connection), the keep-alive and every request that is not GET or HEAD.
    /// </summary>
    public static bool NeedsStatusCode(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
            || request.Path.StartsWithSegments(HubPath, StringComparison.OrdinalIgnoreCase)
            || request.Path.Equals(KeepAlivePath, StringComparison.OrdinalIgnoreCase);
    }

    private static Task Challenge(RedirectContext<CookieAuthenticationOptions> context, int statusCode)
    {
        if (NeedsStatusCode(context.Request))
        {
            context.Response.StatusCode = statusCode;
        }
        else
        {
            context.Response.Redirect(context.RedirectUri);
        }

        return Task.CompletedTask;
    }
}

/// <summary>The lifetimes and the clock of the <c>AdminKit</c> cookie, from <see cref="AdminKitOptions"/>.</summary>
internal sealed class AdminKitCookieSetup(IOptions<AdminKitOptions> options, TimeProvider time) : IConfigureNamedOptions<CookieAuthenticationOptions>
{
    public void Configure(string? name, CookieAuthenticationOptions cookie)
    {
        ArgumentNullException.ThrowIfNull(cookie);
        if (name != AdminKitAuthentication.Scheme)
        {
            return;
        }

        // A browser session cookie (no "remember me"): IsPersistent stays false at sign-in.
        cookie.ExpireTimeSpan = options.Value.Session.IdleTimeout;

        // The handler would slide before OnValidatePrincipal for every request, also one of a
        // same-site page on another origin. AdminCookieEvents slides only for the admin's own requests.
        cookie.SlidingExpiration = false;
        cookie.TimeProvider = time;
    }

    public void Configure(CookieAuthenticationOptions options) => Configure(Options.DefaultName, options);
}
