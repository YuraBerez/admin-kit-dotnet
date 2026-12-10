using AdminKit.Modules;
using AdminKit.Security;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Modules;

public sealed class AdminImageSourceTests
{
    [Theory]
    [InlineData("https://cdn.example.com", "https://cdn.example.com")]
    [InlineData("HTTPS://CDN.Example.COM:8443", "https://cdn.example.com:8443")]
    [InlineData("http://localhost:9000", "http://localhost:9000")]
    [InlineData("http://127.0.0.1:10000", "http://127.0.0.1:10000")]
    [InlineData("http://127.0.0.2", "http://127.0.0.2")]
    [InlineData("http://[::1]:9000", "http://[::1]:9000")]
    [InlineData("https://[2001:db8::1]:8443", "https://[2001:db8::1]:8443")]
    public void An_origin_is_accepted_and_normalized(string origin, string expected) =>
        Assert.Equal(expected, AdminImageSourceOrigin.Normalize(origin));

    [Theory]
    [InlineData("*")]
    [InlineData("'self'")]
    [InlineData("https://*.example.com")]
    [InlineData("https://a.example.com;script-src *")]
    [InlineData("https://a.example.com,https://b.example.com")]
    [InlineData("https://a.example.com/path")]
    [InlineData("https://a.example.com/")]
    [InlineData("https://a.example.com?x=1")]
    [InlineData("https://user@a.example.com")]
    [InlineData("https://a.example.com b")]
    [InlineData("https://a.example.com\nscript-src *")]
    [InlineData("https://a.example.com:99999")]
    [InlineData("https://a.example.com:")]
    [InlineData("http://cdn.example.com")]
    [InlineData("http://127.evil.example")]
    [InlineData("http://127.0.0.1.evil.example")]
    [InlineData("http://localhost.evil.example")]
    [InlineData("http://10.0.0.1")]
    [InlineData("http://[2001:db8::1]")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:")]
    [InlineData("ftp://a.example.com")]
    [InlineData("https://")]
    [InlineData("https://.example.com")]
    [InlineData("https://a..example.com")]
    [InlineData("")]
    public void Anything_that_is_not_an_origin_is_refused(string value) =>
        Assert.Throws<ArgumentException>(() => AdminImageSourceOrigin.Normalize(value));

    [Fact]
    public void The_policy_lists_each_image_origin_once()
    {
        var module = new LambdaModule("files", b => b.AddImageSource("https://cdn.example.com").AddImageSource("https://CDN.example.com"));
        var other = new LambdaModule("other", b => b.AddImageSource("https://cdn.example.com").AddImageSource("https://img.example.org"));
        var catalog = ModuleKit.Build(module, other);

        var policy = AdminSecurityHeaders.ContentSecurityPolicy("n", catalog.ImageSources);

        Assert.Contains("img-src 'self' data: https://cdn.example.com https://img.example.org; connect-src", policy, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_module_origin_the_policy_is_unchanged() =>
        Assert.Contains("img-src 'self' data:; connect-src 'self'", AdminSecurityHeaders.ContentSecurityPolicy("n", ModuleKit.Build(ModuleKit.Shop()).ImageSources), StringComparison.Ordinal);

    [Fact]
    public void A_call_after_Configure_throws()
    {
        var module = new LambdaModule("files");
        var set = new AdminModuleSet(new ServiceCollection());
        set.Add(module);

        Assert.Throws<InvalidOperationException>(() => module.Builder!.AddImageSource("https://cdn.example.com"));
    }
}
