using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;

namespace AdminKit.IntegrationTests;

/// <summary>Starts the sample host against a PostgreSQL container (Docker is required).</summary>
public sealed class SampleHostFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Development: the sample keeps the default key ring, which AdminKit allows only there.
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:AdminKit", _postgres.GetConnectionString());
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        await _postgres.DisposeAsync();
    }
}
