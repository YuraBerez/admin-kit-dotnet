using Microsoft.Data.SqlClient;
using Npgsql;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace AdminKit.Mcp.IntegrationTests.Infrastructure;

/// <summary>The database provider of a host.</summary>
public enum Provider
{
    PostgreSql,
    SqlServer,
}

/// <summary>
/// The database servers of the suite, one container of each kind for the test class. Each container starts on its
/// first use, so a run without a SQL Server test starts no SQL Server. Each test makes its own database.
/// </summary>
public sealed class DatabaseServers : IAsyncLifetime
{
    private readonly Lazy<Task<PostgreSqlContainer>> _postgres = new(() => StartAsync(new PostgreSqlBuilder("postgres:18-alpine").Build()));

    // The image is mcr.microsoft.com/mssql/server:2019-latest, as in AdminKit.SqlServer.IntegrationTests;
    // ADMINKIT_TEST_MSSQL_IMAGE changes it (the 2019 image is linux/amd64 only).
    private readonly Lazy<Task<MsSqlContainer>> _sqlServer = new(() => StartAsync(new MsSqlBuilder(
        Environment.GetEnvironmentVariable("ADMINKIT_TEST_MSSQL_IMAGE") is { Length: > 0 } image ? image : "mcr.microsoft.com/mssql/server:2019-latest").Build()));

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_postgres.IsValueCreated)
        {
            await (await _postgres.Value).DisposeAsync();
        }

        if (_sqlServer.IsValueCreated)
        {
            await (await _sqlServer.Value).DisposeAsync();
        }
    }

    /// <summary>Creates an empty database and returns the connection string of its owner.</summary>
    public async Task<string> CreateDatabaseAsync(Provider provider)
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        if (provider == Provider.PostgreSql)
        {
            var server = await _postgres.Value;
            var result = await server.ExecScriptAsync($"CREATE DATABASE {name};");
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"psql failed: {result.Stderr}");
            }

            return new NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = name }.ConnectionString;
        }

        var sql = await _sqlServer.Value;
        await using (var connection = new SqlConnection(sql.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = new SqlCommand($"CREATE DATABASE [{name}]; ALTER DATABASE [{name}] SET READ_COMMITTED_SNAPSHOT ON;", connection);
            await command.ExecuteNonQueryAsync();
        }

        return new SqlConnectionStringBuilder(sql.GetConnectionString()) { InitialCatalog = name }.ConnectionString;
    }

    private static async Task<T> StartAsync<T>(T container)
        where T : DotNet.Testcontainers.Containers.IContainer
    {
        await container.StartAsync();
        return container;
    }
}
