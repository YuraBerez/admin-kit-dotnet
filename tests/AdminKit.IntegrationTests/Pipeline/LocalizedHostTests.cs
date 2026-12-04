using System.Net;
using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.Pipeline;

/// <summary>Scenario <c>localized</c>: host <c>ResourcesPath = "Translations"</c> and request culture <c>uk</c>.</summary>
public sealed class LocalizedHostTests
{
    [Fact]
    public async Task The_shell_shows_the_English_strings_and_not_the_resource_keys()
    {
        await using var host = PipelineHost.Create("localized");
        using var client = host.Client();

        using var response = await client.GetAsync("/admin/", host.AdminCookie());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(">Dashboard<", html, StringComparison.Ordinal);
        Assert.Contains("No widgets yet.", html, StringComparison.Ordinal);
        Assert.Contains("Connection lost.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("DashboardEmpty", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ReconnectRetrying", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_request_culture_is_the_host_culture()
    {
        await using var host = PipelineHost.Create("localized");
        using var client = host.Client();

        // Shows that the scenario really runs with culture uk outside the admin.
        Assert.Equal("uk", await client.GetStringAsync(new Uri("/test/culture", UriKind.Relative)));
    }
}
