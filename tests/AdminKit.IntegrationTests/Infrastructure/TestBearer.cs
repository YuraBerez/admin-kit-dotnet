using System.Security.Claims;
using System.Text.Encodings.Web;
using AdminKit.Hosting;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>
/// A test bearer scheme registered through the branch endpoint seam (ADR-0024), with a probe at
/// <c>POST {prefix}/adminkit_mcp</c>. The token <see cref="TokenOf"/> of an admin ID authenticates
/// that admin; every other token fails.
/// </summary>
internal static class TestBearer
{
    public const string Scheme = "Test.Bearer";
    public const string Policy = "Test.Bearer";
    public const string Pattern = "/adminkit_mcp";
    private const string TokenPrefix = "test-token-";

    public static string TokenOf(string adminId) => TokenPrefix + adminId;

    /// <summary>Registers the scheme, its policy, the counters and the registration.</summary>
    public static IServiceCollection AddTestBearer(this IServiceCollection services)
    {
        services.AddSingleton<TestBearerCounters>();
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestBearerHandler>(Scheme, null);
        services.AddAuthorizationBuilder().AddPolicy(Policy, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());
        services.AddSingleton(new AdminBranchEndpoint(Pattern, Scheme, Policy, MapProbe));
        return services;
    }

    private static void MapProbe(IEndpointRouteBuilder group) =>
        group.MapPost(string.Empty, (HttpContext http, AdminAuthenticationState state, IAdminContext admin, TestBearerCounters counters) =>
        {
            Interlocked.Increment(ref counters.Probe);
            return Results.Json(new
            {
                user = http.User.FindFirstValue(ClaimTypes.NameIdentifier),
                state = state.User.FindFirstValue(ClaimTypes.NameIdentifier),
                actor = admin.Actor.Id,
                same = ReferenceEquals(http.User, state.User),
            });
        });
}

/// <summary>How often the handler authenticated and the probe ran, for each host.</summary>
internal sealed class TestBearerCounters
{
    public int Handler;
    public int Probe;
}

/// <summary>Derives from <see cref="AuthenticationHandler{TOptions}"/>, so it keeps its result for the request.</summary>
internal sealed class TestBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, TestBearerCounters counters)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        Interlocked.Increment(ref counters.Handler);
        var header = Request.Headers.Authorization.ToString();
        const string bearer = "Bearer test-token-";
        if (!header.StartsWith(bearer, StringComparison.Ordinal) || header.Length == bearer.Length)
        {
            return Task.FromResult(header.Length == 0 ? AuthenticateResult.NoResult() : AuthenticateResult.Fail("Unknown token."));
        }

        var adminId = header[bearer.Length..];
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, adminId), new Claim(ClaimTypes.Name, "Token " + adminId)], AdminKitAuthentication.Scheme);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }
}
