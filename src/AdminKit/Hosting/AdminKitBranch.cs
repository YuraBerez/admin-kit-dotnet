using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.Security;
using AdminKit.Shell;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace AdminKit.Hosting;

/// <summary>The middleware and endpoints of the AdminKit pipeline branch.</summary>
internal static class AdminKitBranch
{
    public const string GuardDisplayName = "AdminKit branch guard";

    // Set by UseRouting() in a branch of a WebApplication: makes the branch reuse the host route table.
    private const string GlobalEndpointRouteBuilderKey = "__GlobalEndpointRouteBuilder";

    private static readonly object AdminRequestKey = new();

    private static readonly object BearerPrincipalKey = new();

    /// <summary>The page that the branch re-executes to for an admin path without an endpoint.</summary>
    public const string NotFoundPath = "/not-found";

    // Only the files the admin shell loads: blazor.web.js (also fingerprinted and compressed), the
    // AdminKit files and the MudBlazor files. Other _framework files (for example a host WebAssembly
    // client) stay protected.
    private static readonly string[] AnonymousAssetPrefixes = ["_framework/blazor.web.", "_content/AdminKit/", "_content/MudBlazor/"];

    public static void Configure(IApplicationBuilder branch)
    {
        // 1. The host's global routing can already have selected a host endpoint (catch-all, fallback).
        branch.Use(static (context, next) =>
        {
            context.SetEndpoint(null);
            context.Request.RouteValues.Clear();
            MarkAdminRequest(context);

            // What UseAuthentication sets. The cookie handler builds the login redirect and the cookie
            // path from it: {host PathBase}{prefix}. Set first, so a response of an earlier step (403
            // from the hub Origin check, 429) that carries a cookie renewal from the host's implicit
            // authentication gets the admin cookie path too, never the host's path base.
            SetAuthenticationFeature(context);

            // Admin headers that a host OnStarting callback cannot replace (AdminSecurityHeaders).
            AdminResponseFeature.Install(context);
            return next(context);
        });

        // 2. Own route table, not the host's.
        branch.Properties.Remove(GlobalEndpointRouteBuilderKey);

        // 3. Security headers (on every response, also the 404, 403 and 429 below), the host and IP
        // allowlist (404 before authentication), the Sec-Fetch-Site check (a page of another origin
        // cannot use the session), the hub Origin check and the sign-in rate limit. They answer
        // before the status code pages, so a 404, 403 or 429 keeps its own empty response.
        branch.Use(AdminSecurityHeaders.InvokeAsync);
        var accessFilter = branch.ApplicationServices.GetRequiredService<AdminAccessFilter>();
        if (accessFilter.IsActive)
        {
            branch.Use(accessFilter.InvokeAsync);
        }

        branch.Use(AdminFetchMetadata.InvokeAsync);
        branch.Use(AdminHubOriginCheck.InvokeAsync);
        var rateLimiter = branch.ApplicationServices.GetRequiredService<AdminSignInRateLimiter>();
        branch.Use(rateLimiter.InvokeAsync);

        // The 404 page inside the shell, in a new scope (the steps below run again for it).
        branch.UseStatusCodePagesWithReExecute(NotFoundPath, createScopeForStatusCodePages: true);

        // 4.
        branch.UseRouting();

        // Only a path without an endpoint gets the 404 page. A status from an endpoint (the hub's
        // 401, a 400 from antiforgery) keeps its own response.
        branch.Use(static (context, next) =>
        {
            if (context.GetEndpoint() is not null && context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
            {
                statusCodePages.Enabled = false;
            }

            return next(context);
        });

        // 5. and 6.
        branch.Use(AuthenticateAsync);

        // 7. to 9.
        branch.UseAuthorization();
        branch.Use(PrincipalGuardAsync);
        branch.UseAntiforgery();
        branch.UseEndpoints(endpoints =>
        {
            // The manifest is the host's: only the framework and AdminKit files are anonymous (a host
            // fallback policy must not block them). Every other file needs the admin policy, so the
            // branch never opens a host file that the host protects.
            endpoints.MapStaticAssets().Add(static endpoint =>
            {
                if (endpoint is RouteEndpointBuilder route && IsAdminKitAsset(route.RoutePattern.RawText))
                {
                    endpoint.Metadata.Add(new AllowAnonymousAttribute());
                }
                else
                {
                    endpoint.Metadata.Add(new AuthorizeAttribute(AdminKitAuthentication.Policy));
                }
            });
            endpoints.MapGet(AdminCookieEvents.KeepAlivePath, static (HttpContext context) =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    return AdminCookieEvents.IsOwnKeepAlive(context.Request) ? Results.NoContent() : Results.BadRequest();
                })
                .RequireAuthorization(AdminKitAuthentication.Policy)
                .ExcludeFromDescription();
            // The CSV export of the host entities: a GET with a single-use ticket (no CSRF effect).
            endpoints.MapGet(AdminEntityExportEndpoint.Pattern, AdminEntityExportEndpoint.HandleAsync)
                .RequireAuthorization(AdminKitAuthentication.Policy)
                .ExcludeFromDescription();
            var pageAssemblies = endpoints.ServiceProvider.GetRequiredService<AdminPermissionRegistry>().PageAssemblies.Skip(1).ToArray();
            endpoints.MapRazorComponents<AdminApp>()
                .AddAdditionalAssemblies(pageAssemblies)
                // The branch CSP has frame-ancestors 'none' on every HTML response; Blazor's own
                // frame-ancestors 'self' policy would only add a second, weaker header.
                .AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = null)
                .RequireAuthorization(AdminKitAuthentication.Policy);
            endpoints.ServiceProvider.GetService<AdminKitTestEndpoints>()?.Map(endpoints);

            // The endpoints of the friend assemblies (ADR-0024): each group and a catch-all below its
            // pattern carry the marker, so every path below the pattern selects a marked endpoint.
            var registrations = endpoints.ServiceProvider.GetServices<AdminBranchEndpoint>().ToArray();
            foreach (var registration in registrations)
            {
                var group = endpoints.MapGroup(registration.Pattern)
                    .WithMetadata(new McpEndpointMarker(registration.Scheme))
                    .RequireAuthorization(registration.Policy);
                registration.Map(group);

                // No route constraint (not MapFallback, which adds nonfile), no method metadata, order 0:
                // the literal first segment wins on precedence against every unmarked parameter route.
                group.Map("{**rest}", static context =>
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                });
            }

            // After all conventions: the route table of the branch is final here.
            var shadows = AdminBranchRoutes.Check(endpoints.DataSources, registrations);
            if (shadows.Count > 0)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, shadows));
            }
        });
    }

    /// <summary>True for a static asset route of the framework or of the AdminKit package.</summary>
    public static bool IsAdminKitAsset(string? route)
    {
        var path = route?.TrimStart('/') ?? string.Empty;
        return AnonymousAssetPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal));
    }

    public static Task GuardAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    public static void MarkAdminRequest(HttpContext context) => context.Items[AdminRequestKey] = true;

    /// <summary>True for a request that went through the AdminKit branch, for example the admin hub connection.</summary>
    public static bool IsAdminRequest(HttpContext context) => context.Items.ContainsKey(AdminRequestKey);

    // The branch path base has the casing of the request (/ADMIN). The cookie path and the login
    // redirect use the configured prefix, so the cookie path is always the same.
    public static PathString CanonicalPathBase(HttpContext context)
    {
        var pathBase = context.Request.PathBase.Value ?? string.Empty;
        var prefix = context.RequestServices.GetRequiredService<AdminKitPath>().Prefix;
        if (prefix is null || !pathBase.EndsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return context.Request.PathBase;
        }

        return new PathString(pathBase[..^prefix.Length] + prefix);
    }

    private static void SetAuthenticationFeature(HttpContext context) =>
        context.Features.Set<IAuthenticationFeature>(new AuthenticationFeature
        {
            OriginalPath = context.Request.Path,
            OriginalPathBase = CanonicalPathBase(context),
        });

    // Not UseAuthentication(): it uses the host's default scheme, and a host principal (for example
    // JWT) must never be the user in the branch.
    private static Task AuthenticateAsync(HttpContext context, RequestDelegate next)
    {
        SetAuthenticationFeature(context);

        // Selected from the endpoint that routing set, never from the path text (ADR-0024).
        return context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMarker>() is { } marker
            ? BearerPathAsync(context, next, marker)
            : CookiePathAsync(context, next);
    }

    /// <summary>
    /// The bearer path of a marked endpoint: no <c>Origin</c>, no admin cookie, and only the scheme of
    /// the marker. The cookie handler never runs, so there is no login redirect and no renewal.
    /// </summary>
    private static async Task BearerPathAsync(HttpContext context, RequestDelegate next, McpEndpointMarker marker)
    {
        if (context.Request.Headers.ContainsKey(HeaderNames.Origin))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (HasAdminCookie(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_request\"";
            return;
        }

        var result = await context.AuthenticateAsync(marker.Scheme).ConfigureAwait(false);
        context.User = result.Succeeded ? result.Principal : new ClaimsPrincipal(new ClaimsIdentity());
        context.Items[BearerPrincipalKey] = context.User;
        context.RequestServices.GetRequiredService<AdminContext>().Capture(context);

        await next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The cookie path of every other endpoint. Fail closed: a marked endpoint, or a path whose first
    /// segment is a registered pattern (a host matcher policy can make a lower route win), never gets
    /// a cookie principal.
    /// </summary>
    internal static async Task CookiePathAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMarker>() is not null || IsBelowRegisteredPattern(context))
        {
            if (context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
            {
                statusCodePages.Enabled = false;
            }

            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var result = await context.AuthenticateAsync(AdminKitAuthentication.Scheme).ConfigureAwait(false);
        context.User = result.Succeeded ? result.Principal : new ClaimsPrincipal(new ClaimsIdentity());
        context.RequestServices.GetRequiredService<AdminContext>().Capture(context);

        await next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// After the authorization step: on a marked endpoint the user must still be the principal that
    /// the bearer path captured. A host claims transformation that returns a new principal gives
    /// the authorization step another object; such a request fails closed.
    /// </summary>
    private static Task PrincipalGuardAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMarker>() is null)
        {
            return next(context);
        }

        if (!context.Items.TryGetValue(BearerPrincipalKey, out var captured) || !ReferenceEquals(captured, context.User))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return Task.CompletedTask;
        }

        return next(context);
    }

    /// <summary>True when the request carries the admin cookie, also only its chunks or a name in another case.</summary>
    internal static bool HasAdminCookie(HttpRequest request) =>
        request.Cookies.Keys.Any(name => name.StartsWith(AdminKitAuthentication.CookieName, StringComparison.OrdinalIgnoreCase));

    private static bool IsBelowRegisteredPattern(HttpContext context)
    {
        var path = context.Request.Path.Value;
        if (string.IsNullOrEmpty(path) || path.Length < 2)
        {
            return false;
        }

        var end = path.IndexOf('/', 1);
        var first = end < 0 ? path[1..] : path[1..end];
        return context.RequestServices.GetServices<AdminBranchEndpoint>()
            .Any(r => string.Equals(first, r.Segment, StringComparison.OrdinalIgnoreCase));
    }
}
