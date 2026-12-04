using AdminKit.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Maps AdminKit in the host's request pipeline.</summary>
public static class AdminKitApplicationBuilderExtensions
{
    // Set by UseAuthorization() in app.Properties.
    private const string AuthorizationMiddlewareSetKey = "__AuthorizationMiddlewareSet";

    /// <summary>
    /// Maps the admin in its own pipeline branch under <paramref name="prefix"/>. Requests under the
    /// prefix never reach host middleware or endpoints after this call. Call it once, after
    /// <c>services.AddAdminKit(...)</c> and before the host's <c>UseAuthorization()</c>.
    /// </summary>
    /// <param name="app">The host's application builder.</param>
    /// <param name="prefix">The path of the admin, for example <c>/admin</c>: starts with '/', does not end with '/'.</param>
    /// <returns>The same application builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// <c>AddAdminKit</c> was not called, <c>MapAdminKit</c> was already called, or the host already called <c>UseAuthorization()</c>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="prefix"/> is not a valid prefix.</exception>
    public static IApplicationBuilder MapAdminKit(this IApplicationBuilder app, string prefix = "/admin")
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(prefix);

        var path = app.ApplicationServices.GetService<AdminKitPath>()
            ?? throw new InvalidOperationException(
                "AdminKit is not registered. Call services.AddAdminKit(...) before app.MapAdminKit(...).");

        if (AdminKitPath.Validate(prefix) is { } error)
        {
            throw new ArgumentException(error, nameof(prefix));
        }

        if (app.Properties.ContainsKey(AuthorizationMiddlewareSetKey))
        {
            throw new InvalidOperationException(
                "Call app.MapAdminKit(...) before app.UseAuthorization(). Otherwise the host's authorization runs for the admin paths before AdminKit.");
        }

        path.SetMapped(prefix);

        // WebApplication runs its global routing and, when the host does not call them, an implicit
        // UseAuthentication/UseAuthorization before this branch. This anonymous endpoint wins over a
        // host catch-all and fallback, so a host fallback policy does not block the admin paths. It
        // never runs: the branch is terminal and clears the selected endpoint.
        if (app is IEndpointRouteBuilder endpoints)
        {
            endpoints.Map(prefix + "/{**path}", AdminKitBranch.GuardAsync)
                .AllowAnonymous()
                .WithDisplayName(AdminKitBranch.GuardDisplayName)
                .ExcludeFromDescription();
        }

        return app.Map(new PathString(prefix), AdminKitBranch.Configure);
    }
}
