using Microsoft.Data.Sqlite;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace AdminKit.PackageTests;

/// <summary>The database of a packaged host: the PostgreSQL container of the class, a SQL Server container, or a SQLite file.</summary>
internal sealed class PackagedDatabase : IAsyncDisposable
{
    private readonly MsSqlContainer? _sqlServer;
    private readonly string? _sqliteFolder;

    private PackagedDatabase(string connectionString, MsSqlContainer? sqlServer = null, string? sqliteFolder = null)
    {
        ConnectionString = connectionString;
        _sqlServer = sqlServer;
        _sqliteFolder = sqliteFolder;
    }

    public string ConnectionString { get; }

    public static async Task<PackagedDatabase> StartAsync(string provider, PostgreSqlContainer postgres)
    {
        switch (provider)
        {
            case PackagedHost.PostgreSql:
                return new PackagedDatabase(postgres.GetConnectionString());
            case PackagedHost.SqlServer:
                // ADMINKIT_TEST_MSSQL_IMAGE changes the image (the 2019 image is linux/amd64 only).
                var image = Environment.GetEnvironmentVariable("ADMINKIT_TEST_MSSQL_IMAGE") is { Length: > 0 } value ? value : "mcr.microsoft.com/mssql/server:2019-latest";
                var container = new MsSqlBuilder(image).Build();
                await container.StartAsync();
                return new PackagedDatabase(container.GetConnectionString(), sqlServer: container);
            default:
                var folder = Directory.CreateTempSubdirectory("adminkit-package-sqlite-").FullName;
                return new PackagedDatabase(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "host.db") }.ToString(), sqliteFolder: folder);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_sqlServer is not null)
        {
            await _sqlServer.DisposeAsync();
        }

        if (_sqliteFolder is not null)
        {
            Directory.Delete(_sqliteFolder, recursive: true);
        }
    }
}
