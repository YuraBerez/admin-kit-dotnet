using System.Globalization;
using System.Text.Encodings.Web;
using AdminKit.Mcp.Tokens;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Mcp;

/// <summary>The bearer scheme and the policy of the MCP endpoint (ADR-0024, "Endpoint authentication").</summary>
internal static class AdminMcpAuthentication
{
    /// <summary>The authentication scheme. It runs only on the MCP endpoint, inside the admin branch.</summary>
    public const string Scheme = "AdminKit.Mcp";

    /// <summary>The authorization policy: only <see cref="Scheme"/> and an authenticated user.</summary>
    public const string Policy = "AdminKit.Mcp";
}

/// <summary>Reads the bearer token of a request on the MCP endpoint (<c>McpTokenAuthenticator</c>).</summary>
internal interface IAdminMcpTokenAuthenticator
{
    /// <summary>
    /// The result for the request: <see cref="AuthenticateResult.NoResult"/> without a token,
    /// <see cref="AuthenticateResult.Fail(string)"/> for a token that is not valid, or a success with a
    /// ticket of <see cref="AdminMcpAuthentication.Scheme"/>.
    /// </summary>
    Task<AuthenticateResult> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken);
}

/// <summary>
/// The handler of <see cref="AdminMcpAuthentication.Scheme"/>. It derives from
/// <see cref="AuthenticationHandler{TOptions}"/>, so it keeps its result for the request: the branch step
/// and the authorization step see the same principal. The challenge is <c>401</c> with
/// <c>WWW-Authenticate: Bearer</c>, never a redirect, or <c>429</c> with <c>Retry-After</c> when the
/// failed-authentication limit of the client address refused the request. The forbid is <c>403</c>
/// with no <c>Location</c> and no cookie.
/// </summary>
internal sealed class AdminMcpBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Context.RequestServices.GetRequiredService<IAdminMcpTokenAuthenticator>().AuthenticateAsync(Context, Context.RequestAborted);

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Context.Items.TryGetValue(McpTokenAuthenticator.RateLimitedKey, out var value) && value is TimeSpan wait)
        {
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        }

        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }
}
