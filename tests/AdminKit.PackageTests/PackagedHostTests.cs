using System.Net;
using Testcontainers.PostgreSql;

namespace AdminKit.PackageTests;

/// <summary>
/// A host with no Razor components of its own, built from the packed AdminKit .nupkg. The admin
/// shell loads <c>_framework/blazor.web.js</c>; without the file the interactive pages do not start.
/// </summary>
public sealed class PackagedHostTests : IClassFixture<PackagedHost>, IAsyncLifetime
{
    private const string ScriptPath = "/admin/_framework/blazor.web.js";

    private readonly PackagedHost _host;
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public PackagedHostTests(PackagedHost host) => _host = host;

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task Host_with_RequiresAspNetWebAssets_serves_blazor_web_js()
    {
        var (dir, output) = await _host.BuildAsync("with-assets", "<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>");

        Assert.DoesNotContain("ADMINKIT001", output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, await PackagedHost.GetStatusAsync(dir, _postgres.GetConnectionString(), ScriptPath));
    }

    [Fact]
    public async Task Host_without_RequiresAspNetWebAssets_gets_a_build_warning()
    {
        var (_, output) = await _host.BuildAsync("without-assets", string.Empty);

        Assert.Contains("warning ADMINKIT001", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminKitSuppressWebAssetsCheck_silences_the_warning()
    {
        var (_, output) = await _host.BuildAsync("suppressed", "<AdminKitSuppressWebAssetsCheck>true</AdminKitSuppressWebAssetsCheck>");

        Assert.DoesNotContain("ADMINKIT001", output, StringComparison.Ordinal);
    }
}
