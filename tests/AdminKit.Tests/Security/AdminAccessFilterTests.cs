using System.Net;
using AdminKit.Security;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Tests.Security;

public sealed class AdminAccessFilterTests
{
    [Theory]
    [InlineData("admin.example.com", "https", "admin.example.com", true)]
    [InlineData("admin.example.com", "https", "ADMIN.example.com", true)]
    [InlineData("admin.example.com", "https", "admin.example.com:8443", true)]
    [InlineData("admin.example.com", "https", "app.example.com", false)]
    [InlineData("admin.example.com", "https", "admin.example.com.evil.example", false)]
    [InlineData("admin.example.com:443", "https", "admin.example.com", true)]
    [InlineData("admin.example.com:443", "https", "admin.example.com:443", true)]
    [InlineData("admin.example.com:443", "http", "admin.example.com", false)]
    [InlineData("admin.example.com:443", "https", "admin.example.com:8443", false)]
    [InlineData("admin.example.com:*", "https", "admin.example.com:8443", true)]
    [InlineData("*.example.com", "https", "admin.example.com", true)]
    [InlineData("*.example.com", "https", "a.b.example.com", true)]
    [InlineData("*.example.com", "https", "example.com", false)]
    [InlineData("*.example.com", "https", "evilexample.com", false)]
    [InlineData("10.0.0.5", "https", "10.0.0.5", true)]
    [InlineData("[2001:db8::1]:443", "https", "[2001:db8::1]", true)]
    public void Host_rules(string allowed, string scheme, string host, bool matches)
    {
        var filter = Filter(new AdminKitOptions().RequireHost(allowed));

        Assert.Equal(matches, filter.IsAllowed(Context(scheme, host, "192.0.2.10")));
    }

    [Fact]
    public void A_request_without_a_host_header_is_refused_when_hosts_are_set() =>
        Assert.False(Filter(new AdminKitOptions().RequireHost("admin.example.com")).IsAllowed(Context("https", null, "192.0.2.10")));

    [Fact]
    public void One_of_many_hosts_is_enough()
    {
        var filter = Filter(new AdminKitOptions().RequireHost("admin.example.com").RequireHost("backoffice.example.com"));

        Assert.True(filter.IsAllowed(Context("https", "backoffice.example.com", "192.0.2.10")));
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("10.255.255.255", true)]
    [InlineData("11.0.0.1", false)]
    [InlineData("::ffff:10.1.2.3", true)]
    [InlineData("2001:db8:1::5", true)]
    [InlineData("2001:db9::5", false)]
    [InlineData(null, false)]
    public void Network_rules(string? address, bool allowed)
    {
        var filter = Filter(new AdminKitOptions().AllowNetworks("10.0.0.0/8", "2001:db8::/32"));

        Assert.Equal(allowed, filter.IsAllowed(Context("https", "admin.example.com", address)));
    }

    [Fact]
    public void Without_rules_every_request_passes()
    {
        var filter = Filter(new AdminKitOptions());

        Assert.False(filter.IsActive);
        Assert.True(filter.IsAllowed(Context("https", null, null)));
    }

    [Fact]
    public void Hosts_and_networks_must_both_match()
    {
        var filter = Filter(new AdminKitOptions().RequireHost("admin.example.com").AllowNetworks("10.0.0.0/8"));

        Assert.True(filter.IsAllowed(Context("https", "admin.example.com", "10.0.0.1")));
        Assert.False(filter.IsAllowed(Context("https", "app.example.com", "10.0.0.1")));
        Assert.False(filter.IsAllowed(Context("https", "admin.example.com", "192.0.2.10")));
    }

    private static AdminAccessFilter Filter(AdminKitOptions options) => new(Microsoft.Extensions.Options.Options.Create(options));

    private static DefaultHttpContext Context(string scheme, string? host, string? address)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = scheme;
        if (host is not null)
        {
            context.Request.Host = new HostString(host);
        }

        context.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address);
        return context;
    }
}
