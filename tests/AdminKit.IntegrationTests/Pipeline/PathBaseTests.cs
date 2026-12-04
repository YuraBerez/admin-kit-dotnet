using System.Net;
using System.Net.WebSockets;
using System.Text;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.Pipeline;

/// <summary>Scenario <c>pathbase</c>: <c>UsePathBase("/app")</c> before <c>MapAdminKit("/admin")</c>.</summary>
public sealed class PathBaseTests
{
    [Fact]
    public async Task The_login_redirect_keeps_the_host_path_base_once()
    {
        await using var host = PipelineHost.Create("pathbase");
        using var client = host.Client();

        using var response = await client.GetAsync("/app/admin/");

        PipelineHost.AssertLoginRedirect(response, "/app/admin/login", "/app/admin/");
    }

    [Fact]
    public async Task The_cookie_path_is_the_host_path_base_and_the_prefix()
    {
        await using var host = PipelineHost.Create("pathbase");
        using var client = host.Client();

        using var response = await client.GetAsync("/app/admin/test/sign-in");

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("path=/app/admin", cookie.Split("; "));
    }

    [Fact]
    public async Task With_a_cookie_the_shell_and_the_hub_work()
    {
        await using var host = PipelineHost.Create("pathbase");
        using var client = host.Client();
        var cookie = host.AdminCookie();

        using var shell = await client.GetAsync("/app/admin/", cookie);
        using var negotiate = await client.NegotiateAsync("/app/admin/_blazor", cookie);
        using var anonymousNegotiate = await client.NegotiateAsync("/app/admin/_blazor");

        Assert.Contains("<base href=\"/app/admin/\" />", await shell.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, negotiate.StatusCode);
        PipelineHost.AssertDenied(anonymousNegotiate);
    }

    [Fact]
    public async Task A_SignalR_handshake_on_the_admin_hub_succeeds()
    {
        await using var host = PipelineHost.Create("pathbase");
        var cookie = host.AdminCookie();
        var webSockets = host.Server.CreateWebSocketClient();
        webSockets.ConfigureRequest = request =>
        {
            request.Headers.Cookie = cookie;
            request.Headers.Origin = PipelineHost.OwnOrigin;
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        using var socket = await webSockets.ConnectAsync(new Uri("ws://localhost/app/admin/_blazor"), timeout.Token);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"blazorpack\",\"version\":1}\u001e"), WebSocketMessageType.Text, true, timeout.Token);
        var buffer = new byte[256];
        var result = await socket.ReceiveAsync(buffer, timeout.Token);

        Assert.Equal("{}\u001e", Encoding.UTF8.GetString(buffer, 0, result.Count));
    }
}
