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
    public static TestHostFactory Create(string scenario, string? prefix = null, string? connectionString = null, bool testModule = false)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Scenario"] = scenario,
            ["ConnectionStrings:AdminKit"] = connectionString ?? "Host=localhost;Database=unused",
            ["Jwt:Key"] = Convert.ToBase64String(JwtKey),
            ["AdminKit:TestModule"] = testModule ? "true" : "false",
        };
        if (prefix is not null)
        {
            settings["AdminKit:Prefix"] = prefix;
        }

        return new TestHostFactory(settings);
    }

    /// <summary>A client that does not follow redirects and keeps no cookies.</summary>
    public static HttpClient Client(this TestHostFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    /// <summary>A valid admin cookie, protected with the host's AdminKit cookie options. #4 replaces it with a real sign-in.</summary>
    public static string AdminCookie(this TestHostFactory factory) => factory.AdminCookie("admin-1", mfa: false);

    /// <summary>A valid admin cookie for an admin ID, with <c>amr</c> = <c>pwd</c> and, for <paramref name="mfa"/>, <c>mfa</c> (the claims #4 issues).</summary>
    public static string AdminCookie(this TestHostFactory factory, Guid adminId, bool mfa = false) => factory.AdminCookie(adminId.ToString(), mfa);

    private static string AdminCookie(this TestHostFactory factory, string adminId, bool mfa)
    {
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AdminKitAuthentication.Scheme);
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, adminId), new(ClaimTypes.Name, AdminName), new("amr", "pwd") };
        if (mfa)
        {
            claims.Add(new Claim("amr", "mfa"));
        }

        var identity = new ClaimsIdentity(claims, AdminKitAuthentication.Scheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), AdminKitAuthentication.Scheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    public static string Jwt() => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = TestHost.Program.JwtIssuer,
        Audience = TestHost.Program.JwtIssuer,
        Claims = new Dictionary<string, object> { ["sub"] = "api-user" },
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(JwtKey), SecurityAlgorithms.HmacSha256),
    });

    public static async Task<HttpResponseMessage> SendAsync(this HttpClient client, HttpMethod method, string url, string? cookie = null, string? jwt = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative));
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

    /// <summary>The negotiate request of a SignalR client.</summary>
    public static Task<HttpResponseMessage> NegotiateAsync(this HttpClient client, string hub, string? cookie = null, string? jwt = null) =>
        client.SendAsync(HttpMethod.Post, hub + "/negotiate?negotiateVersion=1", cookie, jwt);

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
