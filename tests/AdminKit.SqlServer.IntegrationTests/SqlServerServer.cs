using AdminKit.Database.Tests;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;

namespace AdminKit.SqlServer.IntegrationTests;

/// <summary>
/// One SQL Server container for all test classes (test group <see cref="SqlServerTestGroup"/>). The
/// image is <c>mcr.microsoft.com/mssql/server:2019-latest</c>; <c>ADMINKIT_TEST_MSSQL_IMAGE</c> changes it
/// (the 2019 image is linux/amd64 only).
/// </summary>
public sealed class SqlServerServer : IAsyncLifetime
{
    public const string UserPassword = "Test-only-Passw0rd!";

    private readonly MsSqlContainer _container = new MsSqlBuilder(
        Environment.GetEnvironmentVariable("ADMINKIT_TEST_MSSQL_IMAGE") is { Length: > 0 } image ? image : "mcr.microsoft.com/mssql/server:2019-latest").Build();

    public SqlServerServer()
    {
        Snapshot = new SqlServerDatabase(this, readCommittedSnapshot: true);
        NoSnapshot = new SqlServerDatabase(this, readCommittedSnapshot: false);
    }

    /// <summary>Databases with <c>READ_COMMITTED_SNAPSHOT ON</c> (the Azure SQL Database default).</summary>
    public SqlServerDatabase Snapshot { get; }

    /// <summary>Databases with <c>READ_COMMITTED_SNAPSHOT OFF</c>.</summary>
    public SqlServerDatabase NoSnapshot { get; }

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>A new database; returns the connection string of the server administrator (dbo).</summary>
    public async Task<string> CreateDatabaseAsync(bool readCommittedSnapshot)
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await ExecuteAsync(_container.GetConnectionString(), $"CREATE DATABASE [{name}]; ALTER DATABASE [{name}] SET READ_COMMITTED_SNAPSHOT {(readCommittedSnapshot ? "ON" : "OFF")};");
        return new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = name }.ConnectionString;
    }

    /// <summary>Makes a login and a user of it in the database of <paramref name="connectionString"/>, then runs <paramref name="setup"/> there ({0} is the user).</summary>
    public async Task<string> CreateUserAsync(string connectionString, string prefix = "user", string setup = "")
    {
        var name = $"{prefix}_{Guid.NewGuid():N}"[..30];
        await ExecuteAsync(_container.GetConnectionString(), $"CREATE LOGIN [{name}] WITH PASSWORD = '{UserPassword}', CHECK_POLICY = OFF;");
        await ExecuteAsync(connectionString, $"CREATE USER [{name}] FOR LOGIN [{name}]; " + string.Format(System.Globalization.CultureInfo.InvariantCulture, setup, $"[{name}]"));
        return name;
    }

    /// <summary>The connection string of <paramref name="connectionString"/> as another user.</summary>
    public static string As(string connectionString, string user) =>
        new SqlConnectionStringBuilder(connectionString) { UserID = user, Password = UserPassword }.ConnectionString;

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>The shared database suites on SQL Server.</summary>
public sealed class SqlServerDatabase(SqlServerServer server, bool readCommittedSnapshot) : IAdminDatabase
{
    public string Name => "SQL Server";

    public bool HasRoles => true;

    public bool ParallelWriters => true;

    public Task<string> CreateDatabaseAsync() => server.CreateDatabaseAsync(readCommittedSnapshot);

    public void Use(AdminKitOptions options, string connectionString) => options.UseSqlServer(connectionString);

    public void UseHost(DbContextOptionsBuilder builder, string connectionString) => builder.UseSqlServer(connectionString);
}

[CollectionDefinition(Name)]
public sealed class SqlServerTestGroup : ICollectionFixture<SqlServerServer>
{
    public const string Name = "SQL Server";
}

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerMigrationTests(SqlServerServer server) : MigrationSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerUnitOfWorkTests(SqlServerServer server) : UnitOfWorkSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerUnitOfWorkWithoutSnapshotTests(SqlServerServer server) : UnitOfWorkSuite(server.NoSnapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerEntityConcurrencyTests(SqlServerServer server) : EntityConcurrencySuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerEntityDeleteTests(SqlServerServer server) : EntityDeleteSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerAuditTests(SqlServerServer server) : AuditSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerErrorTests(SqlServerServer server) : ErrorSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerErrorWithoutSnapshotTests(SqlServerServer server) : ErrorSuite(server.NoSnapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerSearchTests(SqlServerServer server) : SearchSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerFeatureFlagTests(SqlServerServer server) : FeatureFlagSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerQuizTests(SqlServerServer server) : QuizSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerChallengeTests(SqlServerServer server) : ChallengeSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerDashboardLayoutTests(SqlServerServer server) : DashboardLayoutSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerSessionTests(SqlServerServer server) : SessionSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerMcpTokenTests(SqlServerServer server) : McpTokenSuite(server.Snapshot);

[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerUpgradeTests(SqlServerServer server) : UpgradeSuite(server.Snapshot)
{
    [Fact(Skip = "0.3.0 shipped PostgreSQL only: this provider has no 0.3.0 schema.")]
    public void Rows_of_the_0_3_0_schema_survive_the_upgrade_and_the_services_read_them()
    {
    }
}
