using System.Net;
using System.Text;
using AdminKit.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;

namespace AdminKit.Mcp.Tests;

/// <summary>The endpoint in the admin branch with the bearer scheme only (ADR-0024, "Endpoint authentication").</summary>
public sealed class EndpointTests
{
    private static readonly string[] AdminKitTools = [.. new[] { "search_audit", "get_audit_entry", "whoami", "list_entities", "describe_entity", "search_rows", "get_row" }.Order(StringComparer.Ordinal)];

    [Fact]
    public async Task A_POST_without_a_token_gets_the_bearer_challenge_never_the_login_redirect_or_a_cookie()
    {
        await using var host = await McpHost.StartAsync();
        using var client = host.Client();

        using var response = await client.PostAsync(McpHost.Endpoint, Json("{}"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.Null(response.Headers.Location);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task The_package_authenticator_refuses_a_token_that_is_not_a_token()
    {
        await using var host = await McpHost.StartAsync(realTokens: true);
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpHost.Endpoint) { Content = Json("{}") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + McpHost.Token);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task A_request_with_the_admin_cookie_gets_401_invalid_request_also_with_a_token()
    {
        await using var host = await McpHost.StartAsync();
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpHost.Endpoint) { Content = Json("{}") };
        request.Headers.TryAddWithoutValidation("Cookie", "__Secure-AdminKit=value");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + McpHost.Token);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer error=\"invalid_request\"", response.Headers.WwwAuthenticate.ToString());
        Assert.Null(host.Probe.AuthenticatedEndpoint);
    }

    [Fact]
    public async Task A_request_with_an_Origin_header_gets_403()
    {
        await using var host = await McpHost.StartAsync();
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpHost.Endpoint) { Content = Json("{}") };
        request.Headers.TryAddWithoutValidation("Origin", "https://app.example.com");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + McpHost.Token);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("DELETE")]
    public async Task GET_and_DELETE_reach_only_the_marked_catch_all_never_the_MCP_handler(string method)
    {
        await using var host = await McpHost.StartAsync();
        using var client = host.Client();

        using var anonymous = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), McpHost.Endpoint));
        using var request = new HttpRequestMessage(new HttpMethod(method), McpHost.Endpoint);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + McpHost.Token);
        using var authenticated = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Bearer", anonymous.Headers.WwwAuthenticate.ToString());
        Assert.Equal(HttpStatusCode.NotFound, authenticated.StatusCode);
        var endpoint = host.Probe.AuthenticatedEndpoint!;
        Assert.NotNull(endpoint.Metadata.GetMetadata<McpEndpointMarker>());
        Assert.Null(endpoint.Metadata.GetMetadata<AdminMcpEndpointMetadata>());
    }

    [Fact]
    public async Task The_MCP_endpoint_has_both_markers_and_serves_the_AdminKit_server()
    {
        await using var host = await McpHost.StartAsync();

        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var tools = await client.ListToolsAsync();

        Assert.Equal(AdminKitTools, tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Equal("AdminKit", client.ServerInfo!.Name);
        var endpoint = host.Probe.AuthenticatedEndpoint!;
        Assert.Equal("AdminKit.Mcp", endpoint.Metadata.GetMetadata<McpEndpointMarker>()!.Scheme);
        Assert.Same(AdminMcpEndpointMetadata.Instance, endpoint.Metadata.GetMetadata<AdminMcpEndpointMetadata>());
        Assert.Equal(["POST"], endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()!.HttpMethods);
    }

    [Fact]
    public async Task A_host_without_AddMcp_has_no_MCP_endpoint_and_no_MCP_services()
    {
        await using var host = await McpHost.StartAsync(addMcp: false);
        using var client = host.Client();

        using var response = await client.PostAsync(McpHost.Endpoint, Json("{}"));

        // Only the GET routes of the admin shell match the path: no MCP handler, no bearer challenge.
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        Assert.Null(host.Services.GetService<AdminBranchEndpoint>());
        Assert.Null(host.Services.GetService<AdminMcpSessionIsolation>());
        Assert.Empty(host.Services.GetServices<IPostConfigureOptions<HttpServerTransportOptions>>());
    }

    [Fact]
    public async Task A_host_with_one_scheme_keeps_its_implicit_default_with_AddMcp()
    {
        await using var host = await McpHost.StartAsync(services: s => s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, HostHandler>("Host", null));

        var schemes = host.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        Assert.Equal("Host", (await schemes.GetDefaultAuthenticateSchemeAsync())?.Name);
    }

    [Fact]
    public async Task A_stateful_host_transport_stops_MapAdminKit_also_when_the_host_sets_it_before_AddMcp()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => McpHost.StartAsync(
            first: s => s.AddMcpServer().WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateful)));

        Assert.Contains("SessionMode is Stateful", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_post_configure_that_replaces_the_wrapper_stops_MapAdminKit()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => McpHost.StartAsync(
            services: s => s.PostConfigure<HttpServerTransportOptions>(o => o.ConfigureSessionOptions = (_, _, _) => Task.CompletedTask)));

        Assert.Contains("is not the AdminKit wrapper", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_ConfigureSessionOptions_set_with_Configure_is_wrapped_and_the_start_passes()
    {
        var calls = 0;
        await using var host = await McpHost.StartAsync(services: s => s.AddMcpServer().WithHttpTransport(o => o.ConfigureSessionOptions = (_, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        }));

        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await client.ListToolsAsync();

        Assert.Equal(0, calls);
        Assert.DoesNotContain(host.Logs.Entries, e => e.Level >= LogLevel.Warning && e.Category.StartsWith("AdminKit.Mcp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_transport_change_after_the_start_makes_the_endpoint_answer_500()
    {
        await using var host = await McpHost.StartAsync();
        host.Services.GetRequiredService<IOptions<HttpServerTransportOptions>>().Value.ConfigureSessionOptions = (_, _, _) => Task.CompletedTask;
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpHost.Endpoint) { Content = Json("{}") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + McpHost.Token);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains(host.Logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("changed after the start", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_host_ProtocolVersion_applies_to_the_admin_endpoint_before_the_reset()
    {
        // The SDK handler checks the protocol version header against the host IOptions<McpServerOptions>
        // before ConfigureSessionOptions runs (docs/mcp.md, "Host settings that apply before the reset").
        await using var host = await McpHost.StartAsync(services: s => s.AddMcpServer(o => o.ProtocolVersion = "2025-11-25"));
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpHost.Endpoint)
        {
            Content = Json("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}"""),
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + McpHost.Token);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2026-07-28");

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("2025-11-25", body, StringComparison.Ordinal);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private sealed class HostHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
