using System.Net;
using System.Security.Claims;
using System.Text.Json;
using AdminKit.Hosting;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Pipeline;

/// <summary>
/// The branch endpoint seam (ADR-0024, "Endpoint authentication") with a test bearer scheme: the
/// marked endpoints take only the bearer scheme, never the admin cookie, and fail closed.
/// </summary>
public sealed class BranchEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Endpoint = "/admin/adminkit_mcp";
    private const string InvalidRequest = "Bearer error=\"invalid_request\"";

    [Fact]
    public async Task I1_the_cookie_of_one_admin_and_the_token_of_another_get_401_before_any_service()
    {
        await using var host = Host();
        using var client = host.Client();

        using var response = await SendAsync(client, HttpMethod.Post, Endpoint, host.AdminCookie("admin-a"), TestBearer.TokenOf("admin-b"));

        await AssertInvalidRequestAsync(response);
        Assert.Equal(0, Counters(host).Probe);
        Assert.Equal(0, Counters(host).Handler);
    }

    [Fact]
    public async Task I2_a_cookie_due_for_renewal_is_refused_on_the_endpoint_without_a_renewal()
    {
        await using var host = await SignInHost.CreateAsync(postgres, services: s => s.AddTestBearer());
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var browser = await host.SignInAsync("owner@example.com", secret);
        var cookie = $"{AdminCookieName}={browser.Cookie(AdminCookieName)}";

        // Past half of the idle limit: the cookie handler would renew the cookie.
        host.Time.Advance(TimeSpan.FromMinutes(16));
        using var client = host.Factory.CreateClient(new() { BaseAddress = new Uri(SignInHost.Origin), AllowAutoRedirect = false, HandleCookies = false });
        using var endpoint = await SendAsync(client, HttpMethod.Post, Endpoint, cookie, null);
        using var control = await SendAsync(client, HttpMethod.Get, "/admin/profile", cookie, null);

        await AssertInvalidRequestAsync(endpoint);
        Assert.Null(endpoint.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, control.StatusCode);
        Assert.Contains(control.Headers.GetValues("Set-Cookie"), c => c.StartsWith(AdminCookieName + "=", StringComparison.Ordinal));

        // Only the chunks of a large cookie, and the name in another case.
        foreach (var other in new[] { $"{AdminCookieName}C1=part; {AdminCookieName}C2=part", "__secure-adminkit=value" })
        {
            using var response = await SendAsync(client, HttpMethod.Post, Endpoint, other, null);
            await AssertInvalidRequestAsync(response);
            Assert.Null(response.Headers.Location);
        }

        Assert.Equal(0, Counters(host.Factory).Probe);
    }

    [Fact]
    public async Task I2_in_a_host_with_a_default_jwt_scheme_a_cookie_alone_gets_401_without_a_renewal()
    {
        await using var host = Host("jwt");
        using var client = host.Client();

        using var response = await SendAsync(client, HttpMethod.Post, Endpoint, host.AdminCookie(), null);

        await AssertInvalidRequestAsync(response);
    }

    [Fact]
    public async Task I3_an_Origin_header_gets_403_also_with_a_valid_token()
    {
        await using var host = Host();
        using var client = host.Client();

        using var withToken = await SendAsync(client, HttpMethod.Post, Endpoint, null, TestBearer.TokenOf("admin-b"), PipelineHost.OwnOrigin);
        using var alone = await SendAsync(client, HttpMethod.Post, Endpoint, null, null, "https://app.example.com");

        Assert.Equal(HttpStatusCode.Forbidden, withToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, alone.StatusCode);
        Assert.Equal(0, Counters(host).Probe);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer unknown")]
    [InlineData("Basic YTpi")]
    public async Task I4_no_token_or_a_bad_token_gets_the_bearer_challenge_never_the_login_redirect(string? authorization)
    {
        await using var host = Host();
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new StringContent(string.Empty) };
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.Null(response.Headers.Location);
        Assert.Equal(0, Counters(host).Probe);
    }

    [Fact]
    public async Task I5_a_valid_token_is_the_user_the_captured_principal_and_the_actor_as_one_object()
    {
        await using var host = Host();
        using var client = host.Client();

        using var response = await SendAsync(client, HttpMethod.Post, Endpoint, null, TestBearer.TokenOf("admin-b"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var probe = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("admin-b", probe.GetProperty("user").GetString());
        Assert.Equal("admin-b", probe.GetProperty("state").GetString());
        Assert.Equal("admin-b", probe.GetProperty("actor").GetString());
        Assert.True(probe.GetProperty("same").GetBoolean());
        Assert.False(response.Headers.Contains("Set-Cookie"));

        // The handler keeps its result for the request: the branch and the policy read it once.
        Assert.Equal(1, Counters(host).Handler);
    }

    [Fact]
    public async Task I5b_a_host_claims_transformation_that_returns_a_new_principal_fails_closed()
    {
        await using var host = Host(services: s => s.AddTransient<IClaimsTransformation, CloningTransformation>());
        using var client = host.Client();

        using var response = await SendAsync(client, HttpMethod.Post, Endpoint, null, TestBearer.TokenOf("admin-b"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Equal(0, Counters(host).Probe);
    }

    [Theory]
    [InlineData("", "/admin/adminkit_mcp", true)]
    [InlineData("", "/admin/adminkit_mcp/", true)]
    [InlineData("", "/ADMIN/ADMINKIT_MCP", true)]
    [InlineData("", "/admin/adminkit_mcp/.", true)]
    [InlineData("", "/admin/adminkit_mcp%2Fx", false)]
    [InlineData("", "/admin/adminkit%5Fmcp", false)]
    [InlineData("", "/admin/adminkit%5fmcp", false)]
    [InlineData("", "/admin/x/../adminkit_mcp", false)]
    [InlineData("", "/admin/./adminkit_mcp", false)]
    [InlineData("", "/admin//adminkit_mcp", false)]
    [InlineData("", "/adminadminkit_mcp", false)]
    [InlineData("/admin", "/adminkit_mcp", false)]
    [InlineData("/app", "/admin/adminkit_mcp", true)]
    public async Task I6_a_path_variant_is_no_match_or_the_same_answer_as_the_exact_path(string pathBase, string path, bool marked)
    {
        await using var host = Host();
        await using var without = PipelineHost.Create("plain");
        var cookie = host.AdminCookie();

        foreach (var token in new[] { null, TestBearer.TokenOf("admin-b") })
        {
            // Raw values: HttpClient and System.Uri remove dot segments on the client.
            var context = await RawAsync(host, pathBase, path, cookie, token);

            if (marked)
            {
                Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
                Assert.Equal(InvalidRequest, context.Response.Headers.WWWAuthenticate.ToString());
            }
            else
            {
                // No match: the answer of a host without a registration (the 404 page, or 405 for a POST).
                var reference = await RawAsync(without, pathBase, path, cookie, token);
                Assert.Equal(reference.Response.StatusCode, context.Response.StatusCode);
                Assert.True(context.Response.StatusCode is StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed, context.Response.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Assert.Null(context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMarker>());
            }
        }

        Assert.Equal(0, Counters(host).Probe);
        Assert.Equal(0, Counters(host).Handler);
    }

    [Theory]
    [InlineData("GET", Endpoint)]
    [InlineData("PUT", Endpoint)]
    [InlineData("DELETE", Endpoint)]
    [InlineData("HEAD", Endpoint)]
    [InlineData("GET", Endpoint + "/x")]
    [InlineData("POST", Endpoint + "/x/y")]
    [InlineData("GET", Endpoint + "/a.json")]
    public async Task I7_every_path_and_method_below_the_pattern_is_on_the_bearer_path(string method, string url)
    {
        await using var host = Host();
        using var client = host.Client();
        var verb = new HttpMethod(method);

        using var cookieOnly = await SendAsync(client, verb, url, host.AdminCookie(), null);
        using var token = await SendAsync(client, verb, url, null, TestBearer.TokenOf("admin-b"));
        using var origin = await SendAsync(client, verb, url, null, TestBearer.TokenOf("admin-b"), PipelineHost.OwnOrigin);
        using var anonymous = await SendAsync(client, verb, url, null, null);

        await AssertInvalidRequestAsync(cookieOnly);
        Assert.Equal(HttpStatusCode.NotFound, token.StatusCode);
        Assert.Empty(await token.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, origin.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Bearer", anonymous.Headers.WwwAuthenticate.ToString());
        Assert.Null(anonymous.Headers.Location);
        Assert.Equal(0, Counters(host).Probe);
    }

    [Fact]
    public async Task I7_a_CORS_preflight_gets_403_without_CORS_headers()
    {
        await using var host = Host();
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Options, Endpoint);
        request.Headers.Add("Origin", "https://app.example.com");
        request.Headers.Add("Access-Control-Request-Method", "POST");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(response.Headers, h => h.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task I7_a_host_route_on_a_parameter_route_does_not_take_paths_below_the_pattern()
    {
        await using var host = Host(services: s => BranchRoutes(s, e => e.MapGet("/{slug}/{**rest}", (string slug) => Results.Text("catch-all " + slug))
            .RequireAuthorization(AdminKitAuthentication.Policy)));
        using var client = host.Client();

        using var below = await SendAsync(client, HttpMethod.Get, Endpoint + "/x", null, null);
        using var cookie = await SendAsync(client, HttpMethod.Get, Endpoint + "/x", host.AdminCookie(), null);
        using var token = await SendAsync(client, HttpMethod.Get, Endpoint + "/x", null, TestBearer.TokenOf("admin-b"));
        using var other = await SendAsync(client, HttpMethod.Get, "/admin/other/x", null, null);
        using var otherAdmin = await SendAsync(client, HttpMethod.Get, "/admin/other/x", host.AdminCookie(), null);

        Assert.Equal(HttpStatusCode.Unauthorized, below.StatusCode);
        Assert.Equal("Bearer", below.Headers.WwwAuthenticate.ToString());
        await AssertInvalidRequestAsync(cookie);
        Assert.Equal(HttpStatusCode.NotFound, token.StatusCode);
        Assert.Empty(await token.Content.ReadAsStringAsync());

        // Control: the route owns its other paths, on the cookie path.
        PipelineHost.AssertLoginRedirect(other, "/admin/login", "/admin/other/x");
        Assert.Equal("catch-all other", await otherAdmin.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/adminkit_mcp/x")]
    [InlineData("/ADMINKIT_MCP/{id}")]
    public void I7b_a_branch_route_below_the_pattern_stops_the_start(string route)
    {
        using var host = Host(services: s => BranchRoutes(s, e => e.MapGet(route, () => "shadow").AllowAnonymous()));

        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient().Dispose());

        Assert.Contains($"The admin route '{route}'", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("can match paths below '/adminkit_mcp'", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task I7b_the_same_route_without_a_registration_starts()
    {
        await using var host = PipelineHost.Create("plain", services: s => BranchRoutes(s, e => e.MapGet("/adminkit_mcp/x", () => "shadow").AllowAnonymous()));
        using var client = host.Client();

        using var response = await client.GetAsync(Endpoint + "/x");

        Assert.Equal("shadow", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public void A_registration_with_an_unknown_policy_stops_the_start()
    {
        using var host = PipelineHost.Create("plain", services: s =>
        {
            s.AddTestBearer();
            s.AddSingleton(new AdminBranchEndpoint("/adminkit_other", "Test.Bearer.Other", "missing", _ => { }));
            s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestBearerHandler>("Test.Bearer.Other", null);
        });

        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient().Dispose());

        Assert.Contains("the authorization policy 'missing' is not registered", error is Microsoft.Extensions.Options.OptionsValidationException e ? string.Join('\n', e.Failures) : error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task I8_a_token_does_not_open_a_page_and_the_bearer_handler_does_not_run_there()
    {
        await using var host = Host();
        using var client = host.Client();

        using var response = await SendAsync(client, HttpMethod.Get, "/admin/", null, TestBearer.TokenOf("admin-b"));

        PipelineHost.AssertLoginRedirect(response, "/admin/login", "/admin/");
        Assert.Equal(0, Counters(host).Handler);
    }

    [Theory]
    [InlineData("jwt-implicit")]
    [InlineData("jwt-single")]
    [InlineData("jwt")]
    public async Task I9_the_host_jwt_stays_the_default_with_a_registration(string scenario)
    {
        await using var host = Host(scenario);
        using var client = host.Client();

        using var me = await client.GetAsync("/api/me", jwt: PipelineHost.Jwt());
        using var token = await SendAsync(client, HttpMethod.Post, Endpoint, null, TestBearer.TokenOf("admin-b"));

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal("\"api-user\"", await me.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
    }

    [Fact]
    public async Task I9_a_host_without_a_scheme_keeps_the_admin_challenge_and_never_sees_the_admin_cookie()
    {
        await using var with = Host();
        await using var without = PipelineHost.Create("plain");
        using var withClient = with.Client();
        using var withoutClient = without.Client();

        using var challenge = await withClient.GetAsync("/test/host-authorized");
        using var before = await withoutClient.GetAsync("/test/host-authorized");
        using var user = await withClient.GetAsync("/test/host-user", with.AdminCookie());

        Assert.Equal(before.StatusCode, challenge.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        Assert.Equal(before.Headers.Location, challenge.Headers.Location);
        Assert.Equal(string.Empty, await user.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("plain", "GET")]
    [InlineData("plain", "POST")]
    [InlineData("jwt-implicit", "POST")]
    [InlineData("fallback", "GET")]
    [InlineData("fallback", "POST")]
    public async Task I10_without_a_registration_the_path_is_an_unknown_admin_path(string scenario, string method)
    {
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();
        var verb = new HttpMethod(method);

        using var response = await SendAsync(client, verb, Endpoint, host.AdminCookie(), TestBearer.TokenOf("admin-b"));
        using var unknown = await SendAsync(client, verb, "/admin/nope", host.AdminCookie(), TestBearer.TokenOf("admin-b"));

        Assert.Equal(unknown.StatusCode, response.StatusCode);
        Assert.Null(response.Headers.WwwAuthenticate.FirstOrDefault());
        if (method == "GET")
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("Page not found", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    private const string AdminCookieName = "__Secure-AdminKit";

    private static TestHostFactory Host(string scenario = "plain", Action<IServiceCollection>? services = null) =>
        PipelineHost.Create(scenario, services: s =>
        {
            s.AddTestBearer();
            services?.Invoke(s);
        });

    /// <summary>More routes in the branch route table, next to the probes of the test host.</summary>
    private static void BranchRoutes(IServiceCollection services, Action<IEndpointRouteBuilder> map)
    {
        var probes = (AdminKitTestEndpoints?)services.LastOrDefault(d => d.ServiceType == typeof(AdminKitTestEndpoints))?.ImplementationInstance;
        services.AddSingleton(new AdminKitTestEndpoints(endpoints =>
        {
            probes?.Map(endpoints);
            map(endpoints);
        }));
    }

    private static Task<HttpContext> RawAsync(TestHostFactory host, string pathBase, string path, string cookie, string? token) =>
        host.Server.SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Post;
            c.Request.PathBase = new PathString(pathBase.Length == 0 ? null : pathBase);
            c.Request.Path = new PathString(path);
            c.Request.Headers.Cookie = cookie;
            if (token is not null)
            {
                c.Request.Headers.Authorization = "Bearer " + token;
            }
        });

    private static TestBearerCounters Counters(TestHostFactory host) => host.Services.GetRequiredService<TestBearerCounters>();

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? cookie, string? token, string? origin = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (token is not null)
        {
            request.Headers.Add("Authorization", "Bearer " + token);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (method == HttpMethod.Post || method == HttpMethod.Put)
        {
            request.Content = new StringContent(string.Empty);
        }

        return await client.SendAsync(request);
    }

    private static async Task AssertInvalidRequestAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(InvalidRequest, response.Headers.WwwAuthenticate.ToString());
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(AdminCookieName, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The documented clone pattern of a host claims transformation: a new principal each call.</summary>
    private sealed class CloningTransformation : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            var clone = principal.Clone();
            ((ClaimsIdentity)clone.Identity!).AddClaim(new Claim("host-claim", "added"));
            return Task.FromResult(clone);
        }
    }
}
