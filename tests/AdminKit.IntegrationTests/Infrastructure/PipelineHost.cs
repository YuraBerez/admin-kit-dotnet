using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>Test hosts for the pipeline scenarios. They need no database.</summary>
internal static class PipelineHost
{
    public const string AdminName = "Test Admin";

    private static readonly byte[] JwtKey = RandomNumberGenerator.GetBytes(32);

    /// <param name="scenario">The host pipeline.</param>
    /// <param name="prefix">The admin prefix; the default is <c>/admin</c>.</param>
    /// <param name="connectionString">A migrated database; the default is a database that is never opened.</param>
    /// <param name="testModule">Adds the pages and permissions of <c>AdminKit.TestModule</c>.</param>
    /// <param name="mfa">The MFA policy; the default is the AdminKit default.</param>
    /// <param name="extra">More host settings, for example <c>AdminKit:RequireHost</c>.</param>
    /// <param name="services">More service registrations, for example a module (<c>AddAdminModule</c>).</param>
    public static TestHostFactory Create(string scenario, string? prefix = null, string? connectionString = null, bool testModule = false, AdminMfaPolicy? mfa = null, IReadOnlyDictionary<string, string?>? extra = null, Action<IServiceCollection>? services = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Scenario"] = scenario,
            ["ConnectionStrings:AdminKit"] = connectionString ?? "Host=localhost;Database=unused",
            ["Jwt:Key"] = Convert.ToBase64String(JwtKey),
            ["AdminKit:TestModule"] = testModule ? "true" : "false",
            ["AdminKit:SkipAuditStartCheck"] = connectionString is null ? "true" : "false",
        };
        if (prefix is not null)
        {
            settings["AdminKit:Prefix"] = prefix;
        }

        if (mfa is not null)
        {
            settings["AdminKit:Options:Mfa"] = mfa.ToString();
        }

        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        // The forged cookies of these hosts have no stored session row: the registry says every session is active.
        return new TestHostFactory(settings, sc =>
        {
            sc.AddSingleton<AdminKit.Security.IAdminSessionRegistry, ActiveSessions>();
            services?.Invoke(sc);
        });
    }

    private sealed class ActiveSessions : AdminKit.Security.IAdminSessionRegistry
    {
        public Task<bool> IsActiveAsync(Guid sessionId, Guid adminId, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task StartAsync(AdminKit.Security.AdminSessionStart start, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> ContinueAsync(Guid sessionId, string stamp, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    /// <summary>A client that does not follow redirects and keeps no cookies.</summary>
    public static HttpClient Client(this TestHostFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    /// <summary>A valid admin cookie for an admin ID, with <c>amr</c> = <c>pwd</c> and, for <paramref name="mfa"/>, <c>mfa</c>.</summary>
    public static string AdminCookie(this TestHostFactory factory, Guid adminId, bool mfa = false) => factory.AdminCookie(adminId.ToString(), mfa);

    /// <summary>
    /// A valid admin cookie, protected with the host's AdminKit cookie options, for tests of other
    /// features (the sign-in tests use a real sign-in). It has the claims of a real sign-in; its
    /// stamp check is fresh, so the session validation reads no database for the next minute.
    /// </summary>
    public static string AdminCookie(this TestHostFactory factory, string adminId = "admin-1", bool mfa = true, DateTimeOffset? authTime = null, DateTimeOffset? checkedAt = null, DateTimeOffset? issuedAt = null)
    {
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AdminKitAuthentication.Scheme);
        var now = factory.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, adminId),
            new(ClaimTypes.Name, AdminName),
            new(AdminClaims.Stamp, "stamp"),
            new(AdminClaims.SessionId, Guid.NewGuid().ToString()),
            new(AdminClaims.AuthTime, (authTime ?? now).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(AdminClaims.Amr, AdminClaims.Password),
        ];
        if (mfa)
        {
            claims.Add(new Claim(AdminClaims.Amr, AdminClaims.Mfa));
        }

        var issued = issuedAt ?? now;
        var properties = new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued + options.ExpireTimeSpan };
        AdminClaims.SetChecked(properties, checkedAt ?? now);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)), properties, AdminKitAuthentication.Scheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    /// <summary>The origin of the test server, as a browser sends it on hub requests.</summary>
    public const string OwnOrigin = "http://localhost";

    public static string Jwt() => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = TestHost.Program.JwtIssuer,
        Audience = TestHost.Program.JwtIssuer,
        Claims = new Dictionary<string, object> { ["sub"] = "api-user" },
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(JwtKey), SecurityAlgorithms.HmacSha256),
    });

    public static async Task<HttpResponseMessage> SendAsync(this HttpClient client, HttpMethod method, string url, string? cookie = null, string? jwt = null, string? origin = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative));
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (jwt is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        }

        if (method == HttpMethod.Post)
        {
            request.Content = new StringContent(string.Empty);
        }

        return await client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> GetAsync(this HttpClient client, string url, string? cookie = null, string? jwt = null) =>
        client.SendAsync(HttpMethod.Get, url, cookie, jwt);

    /// <summary>The negotiate request of a SignalR client in a browser (with the own origin).</summary>
    public static Task<HttpResponseMessage> NegotiateAsync(this HttpClient client, string hub, string? cookie = null, string? jwt = null, string? origin = OwnOrigin) =>
        client.SendAsync(HttpMethod.Post, hub + "/negotiate?negotiateVersion=1", cookie, jwt, origin);

    public static void AssertLoginRedirect(HttpResponseMessage response, string loginPath, string returnUrl)
    {
        Assert.Equal(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.Equal(loginPath, location.AbsolutePath);
        Assert.Equal("?ReturnUrl=" + Uri.EscapeDataString(returnUrl), location.Query);
    }

    public static void AssertDenied(HttpResponseMessage response) =>
        Assert.True(
            response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Redirect,
            $"Expected 401 or a redirect to the login page, got {(int)response.StatusCode}.");
}
