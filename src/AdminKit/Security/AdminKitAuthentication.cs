using AdminKit.Authorization;
using AdminKit.Hosting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Security;

/// <summary>The AdminKit authentication scheme and authorization policy.</summary>
internal static class AdminKitAuthentication
{
    public const string Scheme = "AdminKit";

    public const string Policy = "AdminKit";

    /// <summary>The name of the admin cookie; a large ticket is split into chunks <c>__Secure-AdminKitC1</c>, ...</summary>
    public const string CookieName = "__Secure-AdminKit";

    /// <summary>The access-denied page, relative to the branch path base like the login path.</summary>
    public const string AccessDeniedPath = "/access-denied";

    /// <summary>The step-up page: a page that needs a session with MFA sends the browser there.</summary>
    public const string StepUpPath = "/step-up";

    public static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = CookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;

        // Relative to the branch path base ({host PathBase}{prefix}). Cookie.Path stays null, so the
        // handler sets the path to the branch path base too.
        options.LoginPath = "/login";
        options.AccessDeniedPath = AccessDeniedPath;

        // A page that failed only for MFA goes to the step-up page, with the same return URL.
        // A request that is not a page load (not GET or HEAD, or AJAX) gets 403 and no redirect, as
        // with the default handler.
        options.Events.OnRedirectToAccessDenied = static context =>
        {
            var uri = context.RedirectUri;
            if (context.HttpContext.Items.ContainsKey(AdminPermissionHandler.MfaRequiredKey))
            {
                uri = StepUpUri(uri);
            }

            var request = context.Request;
            var ajax = string.Equals(request.Headers.XRequestedWith, "XMLHttpRequest", StringComparison.Ordinal)
                || string.Equals(request.Query["X-Requested-With"], "XMLHttpRequest", StringComparison.Ordinal);
            // Also the hub and the keep-alive (AdminCookieEvents.NeedsStatusCode).
            if (ajax || AdminCookieEvents.NeedsStatusCode(request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                if (ajax)
                {
                    context.Response.Headers.Location = uri;
                }

                return Task.CompletedTask;
            }

            context.Response.Redirect(uri);
            return Task.CompletedTask;
        };

        // In a host without a scheme of its own, AdminKit is the implicit default scheme. The admin
        // cookie must never be a host user, so it is valid only for requests to the admin: in the
        // branch, or under the prefix before it (the host's authentication runs before the branch,
        // and the handler keeps its result for the request). Requests under the prefix go only to
        // the terminal branch, never to a host endpoint.
        options.Events.OnValidatePrincipal = static context =>
            IsAdminRequest(context.HttpContext) ? AdminCookieEvents.ValidatePrincipalAsync(context) : Reject(context);
        options.Events.OnRedirectToLogin = AdminCookieEvents.RedirectToLoginAsync;
    }

    /// <summary>The access-denied redirect URI with the step-up page in place of the access-denied page (query kept).</summary>
    internal static string StepUpUri(string accessDeniedUri)
    {
        ArgumentNullException.ThrowIfNull(accessDeniedUri);
        var query = accessDeniedUri.IndexOf('?', StringComparison.Ordinal);
        var path = query < 0 ? accessDeniedUri : accessDeniedUri[..query];
        return path.EndsWith(AccessDeniedPath, StringComparison.Ordinal)
            ? path[..^AccessDeniedPath.Length] + StepUpPath + (query < 0 ? string.Empty : accessDeniedUri[query..])
            : accessDeniedUri;
    }

    private static Task Reject(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        return Task.CompletedTask;
    }

    private static bool IsAdminRequest(HttpContext context)
    {
        if (AdminKitBranch.IsAdminRequest(context))
        {
            return true;
        }

        var prefix = context.RequestServices.GetService<AdminKitPath>()?.Prefix;
        return prefix is not null && context.Request.Path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
