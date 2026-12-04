using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>The Origin check of the admin hub and the long-polling fallback.</summary>
public sealed class HubOriginTests
{
    [Theory]
    [InlineData(null, HttpStatusCode.Forbidden)]
    [InlineData("null", HttpStatusCode.Forbidden)]
    [InlineData("https://app.example.com", HttpStatusCode.Forbidden)]
    [InlineData("http://localhost:8080", HttpStatusCode.Forbidden)]
    [InlineData(PipelineHost.OwnOrigin, HttpStatusCode.OK)]
    public async Task Negotiate_needs_the_own_origin(string? origin, HttpStatusCode expected)
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();

        using var response = await client.NegotiateAsync("/admin/_blazor", host.AdminCookie(), origin: origin);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("https://app.example.com", false)]
    [InlineData(PipelineHost.OwnOrigin, true)]
    public async Task A_websocket_needs_the_own_origin(string? origin, bool connects)
    {
        await using var host = PipelineHost.Create("plain");
        var cookie = host.AdminCookie();
        var webSockets = host.Server.CreateWebSocketClient();
        webSockets.ConfigureRequest = request =>
        {
            request.Headers.Cookie = cookie;
            if (origin is not null)
            {
                request.Headers.Origin = origin;
            }
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        if (connects)
        {
            using var socket = await webSockets.ConnectAsync(new Uri("ws://localhost/admin/_blazor"), timeout.Token);
            Assert.Equal(WebSocketState.Open, socket.State);
        }
        else
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => webSockets.ConnectAsync(new Uri("ws://localhost/admin/_blazor"), timeout.Token));
            Assert.Contains("403", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, "same-site", true)]
    [InlineData(null, "cross-site", true)]
    [InlineData(null, "same-origin", false)]
    [InlineData("https://app.example.com", null, true)]
    public async Task A_poll_get_is_refused_only_from_another_origin(string? origin, string? fetchSite, bool forbidden)
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();
        var token = await NegotiateAsync(client, host.AdminCookie());

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/admin/_blazor?id={token}");
        request.Headers.Add("Cookie", host.AdminCookie());
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (fetchSite is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", fetchSite);
        }

        using var poll = await client.SendAsync(request);

        Assert.Equal(forbidden, poll.StatusCode == HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Long_polling_connects_with_the_headers_a_browser_sends()
    {
        await using var host = PipelineHost.Create("plain");
        using var client = host.Client();
        var cookie = host.AdminCookie();
        var token = await NegotiateAsync(client, cookie);

        // The handshake is a POST (with Origin), the poll a same-origin GET (no Origin).
        using var send = new HttpRequestMessage(HttpMethod.Post, $"/admin/_blazor?id={token}")
        {
            Content = new StringContent("{\"protocol\":\"blazorpack\",\"version\":1}\u001e", Encoding.UTF8, "text/plain"),
        };
        send.Headers.Add("Cookie", cookie);
        send.Headers.Add("Origin", PipelineHost.OwnOrigin);
        send.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var sent = await client.SendAsync(send);

        // The first poll of a long-polling connection returns at once and empty; the next one has the handshake answer.
        using var first = await PollAsync(client, token, cookie);
        using var polled = await PollAsync(client, token, cookie);

        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, polled.StatusCode);
        Assert.Equal("{}\u001e", await polled.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> PollAsync(HttpClient client, string token, string cookie)
    {
        using var poll = new HttpRequestMessage(HttpMethod.Get, $"/admin/_blazor?id={token}");
        poll.Headers.Add("Cookie", cookie);
        poll.Headers.Add("Sec-Fetch-Site", "same-origin");
        return await client.SendAsync(poll);
    }

    private static async Task<string> NegotiateAsync(HttpClient client, string cookie)
    {
        using var negotiate = await client.NegotiateAsync("/admin/_blazor", cookie);
        Assert.Equal(HttpStatusCode.OK, negotiate.StatusCode);
        using var json = JsonDocument.Parse(await negotiate.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("connectionToken").GetString()!;
    }
}
