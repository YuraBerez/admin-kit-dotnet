using System.Net;
using AdminKit.Security;
using Microsoft.AspNetCore.Http;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace AdminKit.Tests.Security;

public sealed class AdminSignInRateLimiterTests
{
    [Theory]
    [InlineData("192.0.2.10", "192.0.2.10")]
    [InlineData("::ffff:192.0.2.10", "192.0.2.10")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff::1", "2001:db8:1:2::/64")]
    public void Partition_by_address_and_ipv6_by_64(string address, string key) =>
        Assert.Equal(key, AdminSignInRateLimiter.PartitionKey(IPAddress.Parse(address)));

    [Theory]
    [InlineData("POST", "/login", true)]
    [InlineData("POST", "/LOGIN/mfa", true)]
    [InlineData("POST", "/login/recovery", true)]
    [InlineData("POST", "/login/enroll", true)]
    [InlineData("POST", "/login/", true)]
    [InlineData("POST", "/login/mfa//", true)]
    [InlineData("POST", "/Login/Recovery/", true)]
    [InlineData("GET", "/login", false)]
    [InlineData("POST", "/logout", false)]
    [InlineData("POST", "/users", false)]
    public void Only_sign_in_form_posts_are_limited(string method, string path, bool limited)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;

        Assert.Equal(limited, AdminSignInRateLimiter.IsLimited(context.Request));
    }

    [Fact]
    public async Task Over_the_limit_gives_429_with_retry_after_and_does_not_call_next()
    {
        var options = new AdminKitOptions();
        options.SignIn.RateLimitPerMinute = 3;
        using var limiter = new AdminSignInRateLimiter(MsOptions.Create(options));
        var calls = 0;

        var statuses = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            var context = Post("192.0.2.10");
            await limiter.InvokeAsync(context, _ =>
            {
                calls++;
                return Task.CompletedTask;
            });
            statuses.Add(context.Response.StatusCode);
            if (i == 3)
            {
                Assert.False(string.IsNullOrEmpty(context.Response.Headers.RetryAfter));
            }
        }

        var other = Post("192.0.2.11");
        await limiter.InvokeAsync(other, _ => Task.CompletedTask);

        Assert.Equal([200, 200, 200, 429], statuses);
        Assert.Equal(3, calls);
        Assert.Equal(200, other.Response.StatusCode);
    }

    private static DefaultHttpContext Post(string ip)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/login";
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        context.Response.Body = new MemoryStream();
        context.RequestServices = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        return context;
    }
}
