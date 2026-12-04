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

    public static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = "__Secure-AdminKit";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;

        // Relative to the branch path base ({host PathBase}{prefix}). Cookie.Path stays null, so the
        // handler sets the path to the branch path base too.
        options.LoginPath = "/login";

        // In a host without a scheme of its own, AdminKit is the implicit default scheme. The admin
        // cookie must never be a host user, so it is valid only for requests to the admin: in the
        // branch, or under the prefix before it (the host's authentication runs before the branch,
        // and the handler keeps its result for the request). Requests under the prefix go only to
        // the terminal branch, never to a host endpoint.
        options.Events.OnValidatePrincipal = static context =>
        {
            if (!IsAdminRequest(context.HttpContext))
            {
                context.RejectPrincipal();
            }

            return Task.CompletedTask;
        };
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
