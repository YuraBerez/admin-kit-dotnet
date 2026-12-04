using System.Security.Claims;
using AdminKit.Security;
using AdminKit.Shell;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Hosting;

/// <summary>The middleware and endpoints of the AdminKit pipeline branch.</summary>
internal static class AdminKitBranch
{
    public const string GuardDisplayName = "AdminKit branch guard";

    // Set by UseRouting() in a branch of a WebApplication: makes the branch reuse the host route table.
    private const string GlobalEndpointRouteBuilderKey = "__GlobalEndpointRouteBuilder";

    private static readonly object AdminRequestKey = new();

    public static void Configure(IApplicationBuilder branch)
    {
        // 1. The host's global routing can already have selected a host endpoint (catch-all, fallback).
        branch.Use(static (context, next) =>
        {
            context.SetEndpoint(null);
            context.Request.RouteValues.Clear();
            MarkAdminRequest(context);
            return next(context);
        });

        // 2. Own route table, not the host's.
        branch.Properties.Remove(GlobalEndpointRouteBuilderKey);

        // 3. Security headers and the host and IP allowlist come here.

        // 4.
        branch.UseRouting();

        // 5. and 6.
        branch.Use(AuthenticateAsync);

        // 7. to 9.
        branch.UseAuthorization();
        branch.UseAntiforgery();
        branch.UseEndpoints(endpoints =>
        {
            // Public package files (CSS, blazor.web.js): a host fallback policy must not block them.
            endpoints.MapStaticAssets().AllowAnonymous();
            endpoints.MapRazorComponents<AdminApp>()
                .AddInteractiveServerRenderMode()
                .RequireAuthorization(AdminKitAuthentication.Policy);
            endpoints.ServiceProvider.GetService<AdminKitTestEndpoints>()?.Map(endpoints);
        });
    }

    public static Task GuardAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    public static void MarkAdminRequest(HttpContext context) => context.Items[AdminRequestKey] = true;

    /// <summary>True for a request that went through the AdminKit branch, for example the admin hub connection.</summary>
    public static bool IsAdminRequest(HttpContext context) => context.Items.ContainsKey(AdminRequestKey);

    // Not UseAuthentication(): it uses the host's default scheme, and a host principal (for example
    // JWT) must never be the user in the branch.
    private static async Task AuthenticateAsync(HttpContext context, RequestDelegate next)
    {
        // What UseAuthentication sets. The cookie handler builds the login redirect and the cookie path
        // from it: {host PathBase}{prefix}.
        context.Features.Set<IAuthenticationFeature>(new AuthenticationFeature
        {
            OriginalPath = context.Request.Path,
            OriginalPathBase = context.Request.PathBase,
        });

        var result = await context.AuthenticateAsync(AdminKitAuthentication.Scheme).ConfigureAwait(false);
        context.User = result.Succeeded ? result.Principal : new ClaimsPrincipal(new ClaimsIdentity());
        context.RequestServices.GetRequiredService<AdminContext>().Capture(context);

        await next(context).ConfigureAwait(false);
    }
}
