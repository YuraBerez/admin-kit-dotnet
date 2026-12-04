using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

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
    }
}
