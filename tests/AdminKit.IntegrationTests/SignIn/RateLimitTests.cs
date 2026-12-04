using System.Net;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.SignIn;

/// <summary>The per-IP rate limit of the sign-in form posts.</summary>
public sealed class RateLimitTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_eleventh_post_in_a_minute_from_one_address_gets_429_and_other_addresses_and_gets_are_not_limited()
    {
        await using var host = await SignInHost.CreateAsync(postgres, new Dictionary<string, string> { ["SignIn:RateLimitPerMinute"] = "10" });
        using var browser = host.NewBrowser();

        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 11; i++)
        {
            last?.Dispose();
            last = await browser.PostAsync("/admin/login", [new("Email", "x@example.com"), new("Password", "x")]);
            statuses.Add(last.StatusCode);
        }

        using var otherAddress = await browser.PostAsync("/admin/login", [], r => r.Headers.Add(TestHost.Program.TestRemoteIpHeader, "198.51.100.7"));
        using var get = await browser.GetAsync("/admin/login");

        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, statuses.Take(10));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[10]);
        Assert.NotNull(last!.Headers.RetryAfter);
        Assert.Contains("Too many attempts", await last.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, otherAddress.StatusCode);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        last.Dispose();
    }
}
