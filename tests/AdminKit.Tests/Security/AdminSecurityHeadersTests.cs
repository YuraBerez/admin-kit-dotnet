using AdminKit.Security;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Tests.Security;

public sealed class AdminSecurityHeadersTests
{
    [Fact]
    public void The_policy_allows_scripts_only_with_the_nonce()
    {
        var policy = AdminSecurityHeaders.ContentSecurityPolicy("abc123==");

        Assert.Equal(
            "default-src 'self'; script-src 'self' 'nonce-abc123=='; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; font-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'",
            policy);
        Assert.DoesNotContain("'unsafe-eval'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", policy, StringComparison.Ordinal);
    }

    [Fact]
    public void The_nonce_is_one_per_request_and_new_for_each_request()
    {
        var first = new DefaultHttpContext();
        var second = new DefaultHttpContext();

        var nonce = AdminCspNonce.Get(first);

        Assert.Equal(nonce, AdminCspNonce.Get(first));
        Assert.NotEqual(nonce, AdminCspNonce.Get(second));
        Assert.Equal(16, Convert.FromBase64String(nonce).Length);
    }

    [Fact]
    public void An_html_response_gets_every_header()
    {
        var context = Context("https", "admin.example.com", "text/html; charset=utf-8");

        AdminSecurityHeaders.Apply(context, hsts: true);

        var headers = context.Response.Headers;
        Assert.Equal(AdminSecurityHeaders.ContentSecurityPolicy(AdminCspNonce.Get(context)), headers.ContentSecurityPolicy.ToString());
        Assert.Equal("max-age=31536000", headers.StrictTransportSecurity.ToString());
        Assert.Equal("nosniff", headers.XContentTypeOptions.ToString());
        Assert.Equal("no-referrer", headers["Referrer-Policy"].ToString());
        Assert.Equal("DENY", headers.XFrameOptions.ToString());
        Assert.Equal("no-store", headers.CacheControl.ToString());
        Assert.Equal("camera=(), microphone=(), geolocation=()", headers["Permissions-Policy"].ToString());
    }

    [Theory]
    [InlineData("text/css")]
    [InlineData("application/javascript")]
    [InlineData(null)]
    public void Other_responses_get_only_the_general_headers(string? contentType)
    {
        var context = Context("https", "admin.example.com", contentType);
        context.Response.Headers.CacheControl = "max-age=3600";

        AdminSecurityHeaders.Apply(context, hsts: true);

        var headers = context.Response.Headers;
        Assert.Equal("nosniff", headers.XContentTypeOptions.ToString());
        Assert.Equal("no-referrer", headers["Referrer-Policy"].ToString());
        Assert.Equal("max-age=31536000", headers.StrictTransportSecurity.ToString());
        Assert.False(headers.ContainsKey("Content-Security-Policy"));
        Assert.False(headers.ContainsKey("X-Frame-Options"));
        Assert.False(headers.ContainsKey("Permissions-Policy"));
        Assert.Equal("max-age=3600", headers.CacheControl.ToString());
    }

    [Fact]
    public void A_host_policy_stays_and_the_admin_policy_is_added()
    {
        var context = Context("https", "admin.example.com", "text/html");
        context.Response.Headers.ContentSecurityPolicy = "upgrade-insecure-requests";

        AdminSecurityHeaders.Apply(context, hsts: true);

        var policies = context.Response.Headers.ContentSecurityPolicy;
        Assert.Equal(2, policies.Count);
        Assert.Equal("upgrade-insecure-requests", policies[0]);
    }

    [Fact]
    public void A_host_hsts_header_is_never_replaced()
    {
        var context = Context("https", "admin.example.com", "text/html");
        context.Response.Headers.StrictTransportSecurity = "max-age=63072000; includeSubDomains; preload";

        AdminSecurityHeaders.Apply(context, hsts: true);

        Assert.Equal("max-age=63072000; includeSubDomains; preload", context.Response.Headers.StrictTransportSecurity.ToString());
    }

    [Theory]
    [InlineData("http", "admin.example.com")]
    [InlineData("https", "localhost")]
    [InlineData("https", "LOCALHOST:5001")]
    [InlineData("https", "127.0.0.1:5001")]
    [InlineData("https", "[::1]:5001")]
    public void No_hsts_on_http_or_on_the_local_machine(string scheme, string host)
    {
        var context = Context(scheme, host, "text/html");

        AdminSecurityHeaders.Apply(context, hsts: true);

        Assert.False(context.Response.Headers.ContainsKey("Strict-Transport-Security"));
    }

    [Fact]
    public void Hsts_can_be_turned_off()
    {
        var context = Context("https", "admin.example.com", "text/html");

        AdminSecurityHeaders.Apply(context, hsts: false);

        Assert.False(context.Response.Headers.ContainsKey("Strict-Transport-Security"));
        Assert.Equal("nosniff", context.Response.Headers.XContentTypeOptions.ToString());
    }

    [Fact]
    public void Host_values_of_the_general_headers_stay()
    {
        var context = Context("https", "admin.example.com", "text/html");
        context.Response.Headers["Referrer-Policy"] = "same-origin";
        context.Response.Headers["Permissions-Policy"] = "camera=()";

        AdminSecurityHeaders.Apply(context, hsts: true);

        Assert.Equal("same-origin", context.Response.Headers["Referrer-Policy"].ToString());
        Assert.Equal("camera=()", context.Response.Headers["Permissions-Policy"].ToString());
    }

    [Fact]
    public void A_page_is_never_framed_also_when_antiforgery_allowed_same_origin()
    {
        var context = Context("https", "admin.example.com", "text/html");
        context.Response.Headers.XFrameOptions = "SAMEORIGIN";

        AdminSecurityHeaders.Apply(context, hsts: true);

        Assert.Equal("DENY", context.Response.Headers.XFrameOptions.ToString());
    }

    private static DefaultHttpContext Context(string scheme, string host, string? contentType)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = scheme;
        context.Request.IsHttps = scheme == "https";
        context.Request.Host = new HostString(host);
        context.Response.ContentType = contentType;
        return context;
    }
}
