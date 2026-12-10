using System.Net;
using System.Security.Cryptography;
using AdminKit.Modules;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace AdminKit.Security;

/// <summary>
/// The CSP nonce of one request. It is kept on the <see cref="HttpContext"/>, not in a scoped
/// service: the 404 page renders again in a new scope and must use the nonce of the header.
/// </summary>
internal static class AdminCspNonce
{
    private static readonly object Key = new();

    /// <summary>The nonce of the request: 16 random bytes, base64. Made on the first call.</summary>
    public static string Get(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Items.TryGetValue(Key, out var value) && value is string nonce)
        {
            return nonce;
        }

        nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Items[Key] = nonce;
        return nonce;
    }
}

/// <summary>
/// The security headers of every admin response, set in <c>Response.OnStarting</c> so that a page,
/// an error and a status response get them too.
/// </summary>
internal static class AdminSecurityHeaders
{
    public const string HstsValue = "max-age=31536000";

    public static string ContentSecurityPolicy(string nonce, IReadOnlyList<string>? imageSources = null) =>
        "default-src 'self'; " +
        // 'strict-dynamic': only scripts with the nonce, and the scripts that they load (Blazor JS
        // initializers, the import() of adminkit-session.js). A CSP3 browser then ignores 'self', so
        // a script URL of the host origin (an upload, a host file) without the nonce is refused
        // after an HTML injection. An older browser falls back to 'self'.
        $"script-src 'nonce-{nonce}' 'strict-dynamic' 'self'; " +
        // Blazor and MudBlazor set style attributes and MudThemeProvider renders an inline <style>;
        // a nonce does not cover style attributes.
        "style-src 'self' 'unsafe-inline'; " +
        ImageSourceDirective(imageSources) + "; connect-src 'self'; font-src 'self'; object-src 'none'; " +
        "frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    // Each origin was checked by AdminImageSourceOrigin when the module recorded it.
    private static string ImageSourceDirective(IReadOnlyList<string>? imageSources) =>
        imageSources is { Count: > 0 }
            ? "img-src 'self' data: " + string.Join(' ', imageSources)
            : "img-src 'self' data:";

    public static Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var hsts = context.RequestServices.GetRequiredService<IOptions<AdminKitOptions>>().Value.Hsts;
        context.Response.OnStarting(static state =>
        {
            var (http, hsts) = ((HttpContext, bool))state;
            Apply(http, hsts);
            return Task.CompletedTask;
        }, (context, hsts));
        return next(context);
    }

    /// <summary>
    /// Adds the headers to the response. A value that the host already set stays, except
    /// <c>X-Frame-Options</c> and <c>Cache-Control</c> of a page; the host CSP stays next to the admin
    /// CSP. On a page these three are locked (<see cref="AdminResponseHeaders"/>): a host
    /// <c>OnStarting</c> callback that runs later cannot replace them.
    /// </summary>
    public static void Apply(HttpContext context, bool hsts)
    {
        ArgumentNullException.ThrowIfNull(context);
        var headers = context.Response.Headers;
        SetIfAbsent(headers, "X-Content-Type-Options", "nosniff");
        SetIfAbsent(headers, "Referrer-Policy", "no-referrer");
        if (hsts && context.Request.IsHttps && !IsLocal(context.Request.Host))
        {
            // Never in place of a host header (UseHsts, or a host value with includeSubDomains).
            SetIfAbsent(headers, "Strict-Transport-Security", HstsValue);
        }

        if (!IsHtml(context.Response.ContentType))
        {
            return;
        }

        // A host policy stays; both apply, so the stricter result counts.
        var imageSources = context.RequestServices?.GetService<AdminModuleCatalog>()?.ImageSources;
        headers.Append("Content-Security-Policy", ContentSecurityPolicy(AdminCspNonce.Get(context), imageSources));
        SetIfAbsent(headers, "Permissions-Policy", "camera=(), microphone=(), geolocation=()");

        var guard = headers as AdminResponseHeaders;
        Set(headers, guard, "Content-Security-Policy", headers.ContentSecurityPolicy);

        // Always DENY: antiforgery sets SAMEORIGIN on every page with a form.
        Set(headers, guard, "X-Frame-Options", "DENY");

        // Admin pages show personal data and one-time secrets.
        Set(headers, guard, "Cache-Control", "no-store");
    }

    private static void Set(IHeaderDictionary headers, AdminResponseHeaders? guard, string name, StringValues value)
    {
        if (guard is null)
        {
            headers[name] = value;
        }
        else
        {
            guard.Lock(name, value);
        }
    }

    private static bool IsHtml(string? contentType) =>
        contentType is not null && contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase);

    // The hosts that UseHsts leaves out too.
    private static bool IsLocal(HostString host)
    {
        var name = host.Host;
        if (string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(name.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
    }

    private static void SetIfAbsent(IHeaderDictionary headers, string name, string value)
    {
        if (!headers.ContainsKey(name))
        {
            headers[name] = value;
        }
    }
}
