using System.Net;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.Pipeline;

/// <summary>Hosts with their own Blazor app at the root: <c>blazor</c> and <c>blazor-identity</c>.</summary>
public sealed class BlazorHostTests
{
    [Theory]
    [InlineData("blazor")]
    [InlineData("blazor-identity")]
    public async Task Host_app_and_admin_both_render(string scenario)
    {
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();

        using var hostPage = await client.GetAsync("/");
        using var adminPage = await client.GetAsync("/admin/", host.AdminCookie());

        Assert.Contains("host-home", await hostPage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var html = await adminPage.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, adminPage.StatusCode);
        Assert.Contains("<base href=\"/admin/\" />", html, StringComparison.Ordinal);
        Assert.DoesNotContain("host-home", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("blazor")]
    [InlineData("blazor-identity")]
    public async Task Each_hub_has_its_own_authorization(string scenario)
    {
        await using var host = PipelineHost.Create(scenario);
        using var client = host.Client();

        using var hostHub = await client.NegotiateAsync("/_blazor");
        using var adminHub = await client.NegotiateAsync("/admin/_blazor");
        using var adminHubWithCookie = await client.NegotiateAsync("/admin/_blazor", host.AdminCookie());

        Assert.Equal(HttpStatusCode.OK, hostHub.StatusCode);
        PipelineHost.AssertDenied(adminHub);
        Assert.Equal(HttpStatusCode.OK, adminHubWithCookie.StatusCode);
    }

    [Fact]
    public async Task The_admin_shows_the_admin_and_not_the_host_provider_state()
    {
        // The host provider returns an anonymous user for every request.
        await using var host = PipelineHost.Create("blazor-identity");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/", host.AdminCookie());

        Assert.Contains($"<main class=\"adminkit-dashboard\">{PipelineHost.AdminName}</main>", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
