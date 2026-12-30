using System.Globalization;
using AdminKit.Authorization;
using AdminKit.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Mcp.Pipeline;

/// <summary>
/// The call limit and the write limit of each token (ADR-0024, "Rate limits"): sliding windows of one minute,
/// 60 buckets of one second (the sum covers 61), in process, for each instance.
/// </summary>
internal sealed class McpCallLimits(AdminMcpOptions options, TimeProvider time)
{
    /// <summary>The width of one bucket.</summary>
    public static readonly TimeSpan Bucket = TimeSpan.FromSeconds(1);

    /// <summary>The buckets of the window.</summary>
    public const int WindowBuckets = 60;

    private readonly McpSlidingCounter<Guid> _calls = new(time, Bucket, WindowBuckets);
    private readonly McpSlidingCounter<Guid> _writes = new(time, Bucket, WindowBuckets);

    /// <summary>The number of keys of both counters (the cleanup test).</summary>
    public int Keys => _calls.Count + _writes.Count;

    /// <summary>Takes one call permit of the token.</summary>
    public bool TryCall(Guid tokenId, out TimeSpan retryAfter) => _calls.TryTake(tokenId, options.RateLimits.CallsPerMinute, 1, out retryAfter);

    /// <summary>Takes one write permit of the token.</summary>
    public bool TryWrite(Guid tokenId, out TimeSpan retryAfter) => _writes.TryTake(tokenId, options.RateLimits.WriteCallsPerMinute, 1, out retryAfter);

    /// <summary>Removes the idle keys (the flusher tick).</summary>
    public void Cleanup()
    {
        _calls.Cleanup();
        _writes.Cleanup();
    }

    /// <summary>The token ID of a token principal, or null.</summary>
    public static Guid? TokenIdOf(System.Security.Claims.ClaimsPrincipal? user) =>
        AdminSessionClaims.AdminIdentity(user) is { } identity && Guid.TryParse(identity.FindFirst(AdminClaims.TokenId)?.Value, out var id) ? id : null;

    /// <summary>
    /// An endpoint convention: every POST takes one call permit of its token after the authentication and before
    /// the SDK handler. No permit: <c>429</c>, <c>Retry-After</c> and a JSON-RPC error body; the request body is
    /// not read, and the refusal goes to the denied aggregate. A principal with no token ID gets <c>403</c>.
    /// </summary>
    internal static void Limit(EndpointBuilder endpoint)
    {
        if (endpoint.RequestDelegate is not { } inner)
        {
            return;
        }

        endpoint.RequestDelegate = async context =>
        {
            if (TokenIdOf(context.User) is not { } tokenId)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var services = context.RequestServices;
            if (services.GetRequiredService<McpCallLimits>().TryCall(tokenId, out var wait))
            {
                await inner(context).ConfigureAwait(false);
                return;
            }

            var admin = services.GetRequiredService<IAdminContext>();
            services.GetRequiredService<McpAuditBuffer>().AddDenied(tokenId, admin.Actor, admin.RemoteIp, admin.CorrelationId, http429: true);
            var seconds = McpSlidingCounter.Seconds(wait);
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32000,\"message\":\"rate_limited\",\"data\":{\"retry_after_seconds\":"
                + seconds.ToString(CultureInfo.InvariantCulture) + "}}}",
                context.RequestAborted).ConfigureAwait(false);
        };
    }
}
