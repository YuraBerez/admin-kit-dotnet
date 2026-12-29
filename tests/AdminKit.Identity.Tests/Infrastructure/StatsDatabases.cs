using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;
using Testcontainers.MsSql;

namespace AdminKit.Identity.Tests.Infrastructure;

/// <summary>The user of the stats tests: three user types (Kind) share one table.</summary>
public sealed class StatsUser : IdentityUser
{
    public string Kind { get; set; } = "customer";

    public DateTimeOffset? CreatedAt { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }
}

public sealed class StatsDbContext(DbContextOptions<StatsDbContext> options) : IdentityDbContext<StatsUser>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        if (Database.IsSqlite())
        {
            // SQLite keeps a DateTimeOffset as text and cannot compare or sort it. A host on SQLite maps
            // the date columns that AdminKit reads (docs/identity.md); the stats suite does the same.
            var converter = new DateTimeOffsetToBinaryConverter();
            builder.Entity<StatsUser>().Property(u => u.CreatedAt).HasConversion(converter);
            builder.Entity<StatsUser>().Property(u => u.LastSignInAt).HasConversion(converter);
            builder.Entity<StatsUser>().Property(u => u.LockoutEnd).HasConversion(converter);
        }
    }
}

/// <summary>One database provider of the stats suite.</summary>
public interface IStatsDatabase
{
    string Name { get; }

    /// <summary>A new empty database; returns its connection string.</summary>
    Task<string> CreateAsync();

    void UseHost(DbContextOptionsBuilder builder, string connectionString);

    void UseAdminKit(AdminKitOptions options, string connectionString);

    /// <summary>Closes the pooled connections of the test host, so that many small databases do not reach the server limit.</summary>
    void Release();
}

public sealed class PostgresStatsDatabase(PostgresFixture postgres) : IStatsDatabase
{
    public string Name => "PostgreSQL";

    public Task<string> CreateAsync() => postgres.CreateDatabaseAsync();

    public void UseHost(DbContextOptionsBuilder builder, string connectionString) => builder.UseNpgsql(connectionString);

    public void UseAdminKit(AdminKitOptions options, string connectionString) => options.UsePostgreSql(connectionString);

    public void Release() => NpgsqlConnection.ClearAllPools();
}

public sealed class SqliteStatsDatabase : IStatsDatabase, IDisposable
{
    private readonly List<string> _files = [];

    public string Name => "SQLite";

    public Task<string> CreateAsync()
    {
        var file = Path.Combine(Path.GetTempPath(), "adminkit-stats-" + Guid.NewGuid().ToString("N") + ".db");
        _files.Add(file);
        return Task.FromResult(new SqliteConnectionStringBuilder { DataSource = file }.ToString());
    }

    public void UseHost(DbContextOptionsBuilder builder, string connectionString) => builder.UseSqlite(connectionString);

    public void UseAdminKit(AdminKitOptions options, string connectionString) => options.UseSqlite(connectionString);

    public void Release() => SqliteConnection.ClearAllPools();

    public void Dispose()
    {
        Release();
        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }
}

/// <summary>One SQL Server container for the test collection. <c>ADMINKIT_TEST_MSSQL_IMAGE</c> changes the image.</summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder(
        Environment.GetEnvironmentVariable("ADMINKIT_TEST_MSSQL_IMAGE") is { Length: > 0 } image ? image : "mcr.microsoft.com/mssql/server:2019-latest").Build();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public async Task<string> CreateDatabaseAsync()
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await using (var connection = new SqlConnection(_container.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = new SqlCommand($"CREATE DATABASE [{name}];", connection);
            await command.ExecuteNonQueryAsync();
        }

        return new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = name }.ConnectionString;
    }
}

[CollectionDefinition(Name)]
public sealed class SqlServerDatabases : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "sqlserver";
}

public sealed class SqlServerStatsDatabase(SqlServerFixture server) : IStatsDatabase
{
    public string Name => "SQL Server";

    public Task<string> CreateAsync() => server.CreateDatabaseAsync();

    public void UseHost(DbContextOptionsBuilder builder, string connectionString) => builder.UseSqlServer(connectionString);

    public void UseAdminKit(AdminKitOptions options, string connectionString) => options.UseSqlServer(connectionString);

    public void Release() => SqlConnection.ClearAllPools();
}
