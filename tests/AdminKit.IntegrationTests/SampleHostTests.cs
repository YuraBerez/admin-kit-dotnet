using System.Net;

namespace AdminKit.IntegrationTests;

public sealed class SampleHostTests(SampleHostFactory factory) : IClassFixture<SampleHostFactory>
{
    [Fact]
    public async Task Health_endpoint_reaches_PostgreSQL()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Root_renders_the_AdminKit_component()
    {
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync(new Uri("/", UriKind.Relative));

        Assert.Contains("adminkit-version", html, StringComparison.Ordinal);
    }
}
