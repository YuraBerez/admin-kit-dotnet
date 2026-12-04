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

        var validator = http.RequestServices.GetRequiredService<AdminSessionValidator>();
        var check = await validator.ValidateAsync(principal, AdminClaims.GetChecked(context.Properties), http.RequestAborted).ConfigureAwait(false);
        if (!check.IsValid)
        {
            context.RejectPrincipal();
            DeleteCookie(context);
            return;
        }

        if (check.CheckedAt is { } checkedAt)
        {
            AdminClaims.SetChecked(context.Properties, checkedAt);
            context.ShouldRenew = true;
        }

        if (AdminPath(http).Equals(KeepAlivePath, StringComparison.OrdinalIgnoreCase))
        {
            context.ShouldRenew = true;
        }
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
        cookie.SlidingExpiration = true;
        cookie.TimeProvider = time;
    }

    public void Configure(CookieAuthenticationOptions options) => Configure(Options.DefaultName, options);
}
