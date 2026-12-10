using System.Security.Cryptography;
using AdminKit.FeatureFlags;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Maps the client endpoint for the remote config values of AdminKit feature flags.</summary>
public static class RemoteConfigEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps <c>GET</c> <paramref name="pattern"/>, which gives the keys marked public (declared keys with
    /// <c>Public = true</c> and dynamic keys with the public switch) by their full configuration keys:
    /// <c>{ "values": { "Banner:Text": "Hello" } }</c>. The values are those of the <c>IConfiguration</c> of
    /// this process. The response has an <c>ETag</c>, answers <c>If-None-Match</c> with 304, and has
    /// <c>Cache-Control: no-cache</c>. No description, source or admin is given.
    /// </summary>
    /// <remarks>
    /// The endpoint needs authorization by default (<c>RequireAuthorization()</c>), as every client
    /// endpoint of a host does. To open it, call <c>.AllowAnonymous()</c> on the result; set your own
    /// policy or rate limit the same way. It does not use the admin cookie or the admin scheme, and it
    /// is not under the admin path. Call <c>AddFeatureFlags</c> or <c>AddAdminKitFeatureFlagReader</c> first.
    /// </remarks>
    /// <param name="endpoints">The endpoint route builder, for example the <c>WebApplication</c>.</param>
    /// <param name="pattern">The route pattern, for example <c>/remote-config</c>.</param>
    /// <returns>The endpoint convention builder, to add the policy of the host.</returns>
    /// <exception cref="InvalidOperationException">The feature flags are not added to the services.</exception>
    public static IEndpointConventionBuilder MapAdminKitRemoteConfig(this IEndpointRouteBuilder endpoints, string pattern = "/remote-config")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        if (endpoints.ServiceProvider.GetService<RemoteConfigBody>() is null)
        {
            throw new InvalidOperationException(
                "The feature flags are not added. Call AddFeatureFlags (or AddAdminKitFeatureFlagReader) before MapAdminKitRemoteConfig.");
        }

        return endpoints.MapGet(pattern, GetAsync).RequireAuthorization();
    }

    private static async Task GetAsync(HttpContext context)
    {
        var body = context.RequestServices.GetRequiredService<RemoteConfigBody>().Build();
        var etag = new EntityTagHeaderValue("\"" + Convert.ToHexStringLower(SHA256.HashData(body)) + "\"");
        var headers = context.Response.Headers;
        headers.CacheControl = "no-cache";
        headers.XContentTypeOptions = "nosniff";
        headers.ETag = etag.ToString();
        if (context.Request.GetTypedHeaders().IfNoneMatch is { Count: > 0 } sent
            && sent.Any(s => s.Tag == "*" || s.Compare(etag, useStrongComparison: false)))
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        context.Response.ContentType = "application/json";
        context.Response.ContentLength = body.Length;
        await context.Response.Body.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
    }
}
