using System.Net;
using AdminKit.Mcp.Tokens;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Mcp.Tests;

/// <summary>The failed-authentication limit for each client address (10 a minute by default).</summary>
public sealed class TokenLimiterTests
{
    private static readonly IPAddress Blocked = IPAddress.Parse("203.0.113.10");

    [Fact]
    public async Task Fifty_valid_calls_from_one_address_pass()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin);

        for (var i = 0; i < 50; i++)
        {
            Assert.Equal(StatusCodes.Status200OK, (await TokenWorld.CallAsync(host, issued, Blocked)).Response.StatusCode);
            time.Advance(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    public async Task Ten_failures_then_the_11th_gets_429_with_Retry_After_and_no_database_read()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        await BlockAsync(host, Blocked);
        var selects = TokenAuthTests.Selects(host);

        var response = await TokenWorld.CallAsync(host, "Bearer " + McpTokenFormat.Create().Token, Blocked);

        Assert.Equal(StatusCodes.Status429TooManyRequests, response.Response.StatusCode);
        Assert.True(int.Parse(response.Response.Headers.RetryAfter.ToString(), System.Globalization.CultureInfo.InvariantCulture) >= 1);
        Assert.Equal(selects, TokenAuthTests.Selects(host));
    }

    [Fact]
    public async Task A_cached_valid_token_passes_from_a_blocked_address_and_an_uncached_one_gets_429()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var cached = await TokenWorld.IssueAsync(host.Services, admin);
        var uncached = await TokenWorld.IssueAsync(host.Services, admin);
        Assert.Equal(StatusCodes.Status200OK, (await TokenWorld.CallAsync(host, cached, Blocked)).Response.StatusCode);

        await BlockAsync(host, Blocked);

        Assert.Equal(StatusCodes.Status200OK, (await TokenWorld.CallAsync(host, cached, Blocked)).Response.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await TokenWorld.CallAsync(host, uncached, Blocked)).Response.StatusCode);
    }

    [Fact]
    public async Task Another_address_is_not_blocked()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        await BlockAsync(host, Blocked);

        var response = await TokenWorld.CallAsync(host, "Bearer " + McpTokenFormat.Create().Token, IPAddress.Parse("203.0.113.11"));

        Assert.Equal(StatusCodes.Status401Unauthorized, response.Response.StatusCode);
    }

    [Fact]
    public async Task An_IPv6_64_is_one_partition()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        await BlockAsync(host, IPAddress.Parse("2001:db8:1:2::1"));

        var same = await TokenWorld.CallAsync(host, "Bearer bad", IPAddress.Parse("2001:db8:1:2:ffff::9"));
        var other = await TokenWorld.CallAsync(host, "Bearer bad", IPAddress.Parse("2001:db8:1:3::1"));

        Assert.Equal(StatusCodes.Status429TooManyRequests, same.Response.StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, other.Response.StatusCode);
    }

    [Fact]
    public async Task A_bad_shape_is_counted_and_the_limit_follows_the_option()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, mcp: o => o.RateLimits.FailedAuthenticationsPerMinute = 2);

        var codes = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            codes.Add((await TokenWorld.CallAsync(host, "Bearer bad", Blocked)).Response.StatusCode);
        }

        Assert.Equal([401, 401, 429], codes);
    }

    private static async Task BlockAsync(McpHost host, IPAddress ip)
    {
        for (var i = 0; i < 10; i++)
        {
            var response = await TokenWorld.CallAsync(host, "Bearer " + McpTokenFormat.Create().Token, ip);
            Assert.Equal(StatusCodes.Status401Unauthorized, response.Response.StatusCode);
        }
    }
}
