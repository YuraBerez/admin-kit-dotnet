using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.Authorization;

/// <summary>Spike P3: the access-denied path is relative to the branch path base, as the login path.</summary>
public sealed class AccessDeniedPathTests
{
    [Theory]
    [InlineData("plain", "/admin")]
    [InlineData("pathbase", "/app/admin")]
    public async Task A_denied_page_redirects_to_the_access_denied_page_of_the_branch(string scenario, string branch)
    {
        // An admin ID that is not a GUID has no roles: no database is needed.
        await using var host = PipelineHost.Create(scenario, testModule: true);
        using var client = host.Client();

        using var response = await client.GetAsync(branch + "/module/read", host.AdminCookie());

        Assert.Equal(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(branch + "/access-denied", response.Headers.Location!.AbsolutePath);
        Assert.Equal("?ReturnUrl=" + Uri.EscapeDataString(branch + "/module/read"), response.Headers.Location.Query);
    }

    [Fact]
    public async Task A_denied_request_that_is_not_a_page_load_gets_403_without_a_redirect()
    {
        await using var host = PipelineHost.Create("plain", testModule: true);
        using var client = host.Client();
        var cookie = host.AdminCookie();

        using var post = await client.SendAsync(HttpMethod.Post, "/admin/module/read", cookie);
        using var ajaxRequest = new HttpRequestMessage(HttpMethod.Get, new Uri("/admin/module/read", UriKind.Relative));
        ajaxRequest.Headers.Add("Cookie", cookie);
        ajaxRequest.Headers.Add("X-Requested-With", "XMLHttpRequest");
        using var ajax = await client.SendAsync(ajaxRequest);

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, post.StatusCode);
        Assert.Null(post.Headers.Location);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, ajax.StatusCode);
        Assert.Equal("/admin/access-denied", ajax.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task The_access_denied_page_opens_under_the_path_base()
    {
        await using var host = PipelineHost.Create("pathbase", testModule: true);
        using var client = host.Client();

        using var response = await client.GetAsync("/app/admin/access-denied", host.AdminCookie());

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Access denied", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
