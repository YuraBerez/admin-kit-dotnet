using System.Net;
using AdminKit.Security;

namespace AdminKit.Tests.Security;

public sealed class AdminSessionTextTests
{
    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36", "Chrome on Windows")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36 Edg/130.0", "Edge on Windows")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15", "Safari on macOS")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0", "Firefox on Linux")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/130.0 Mobile/15E148 Safari/604.1", "Chrome on iOS")]
    [InlineData("Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/130.0 Mobile Safari/537.36 OPR/80.0", "Opera on Android")]
    [InlineData("curl/8.0", "Unknown device")]
    [InlineData("", "Unknown device")]
    [InlineData(null, "Unknown device")]
    public void A_user_agent_becomes_a_short_device_text(string? userAgent, string expected) =>
        Assert.Equal(expected, AdminSessionText.Device(userAgent));

    [Theory]
    [InlineData("Linux", "Linux")]
    [InlineData("Mozilla/5.0 (Macintosh)", "macOS")]
    public void A_user_agent_with_only_a_system_gives_the_system(string userAgent, string expected) =>
        Assert.Equal(expected, AdminSessionText.Device(userAgent));

    [Fact]
    public void A_user_agent_with_only_a_browser_gives_the_browser() =>
        Assert.Equal("Firefox", AdminSessionText.Device("Firefox/130.0"));

    [Theory]
    [InlineData("203.0.113.57", "203.0.113.0")]
    [InlineData("::ffff:203.0.113.57", "203.0.113.0")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1::")]
    public void An_address_keeps_only_its_network_part(string address, string expected) =>
        Assert.Equal(expected, AdminSessionText.Ip(IPAddress.Parse(address)));

    [Fact]
    public void No_address_gives_null() => Assert.Null(AdminSessionText.Ip(null));
}
