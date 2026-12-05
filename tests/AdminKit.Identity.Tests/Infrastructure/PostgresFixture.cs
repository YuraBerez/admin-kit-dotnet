using Npgsql;
using Testcontainers.PostgreSql;

namespace AdminKit.Identity.Tests.Infrastructure;

/// <summary>One PostgreSQL container for the test collection. Each database has a generated name.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Creates an empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        var result = await _container.ExecScriptAsync($"CREATE DATABASE {name};");
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"psql failed: {result.Stderr}");
        }

        return new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = name }.ConnectionString;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresDatabases : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
