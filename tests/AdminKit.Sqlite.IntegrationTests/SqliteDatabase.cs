using AdminKit.Database.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Sqlite.IntegrationTests;

/// <summary>
/// The shared database suites on SQLite: one new database file in a temporary folder for each
/// database, deleted at the end. Not <c>:memory:</c>: the unit of work and the parallel tests need
/// several connections to one database.
/// </summary>
public sealed class SqliteDatabase : IAdminDatabase, IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("adminkit-sqlite-").FullName;

    public string Name => "SQLite";

    public bool HasRoles => false;

    public bool ParallelWriters => false;

    public Task<string> CreateDatabaseAsync() =>
        Task.FromResult(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_folder, $"t_{Guid.NewGuid():N}.db") }.ToString());

    public void Use(AdminKitOptions options, string connectionString) => options.UseSqlite(connectionString);

    public void UseHost(DbContextOptionsBuilder builder, string connectionString) => builder.UseSqlite(connectionString);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }
}

public sealed class SqliteMigrationTests(SqliteDatabase database) : MigrationSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteUnitOfWorkTests(SqliteDatabase database) : UnitOfWorkSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteAuditTests(SqliteDatabase database) : AuditSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteErrorTests(SqliteDatabase database) : ErrorSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteSearchTests(SqliteDatabase database) : SearchSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteFeatureFlagTests(SqliteDatabase database) : FeatureFlagSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteQuizTests(SqliteDatabase database) : QuizSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteChallengeTests(SqliteDatabase database) : ChallengeSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteDashboardLayoutTests(SqliteDatabase database) : DashboardLayoutSuite(database), IClassFixture<SqliteDatabase>;
public sealed class SqliteSessionTests(SqliteDatabase database) : SessionSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteMcpTokenTests(SqliteDatabase database) : McpTokenSuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteUpgradeTests(SqliteDatabase database) : UpgradeSuite(database), IClassFixture<SqliteDatabase>
{
    [Fact(Skip = "0.3.0 shipped PostgreSQL only: this provider has no 0.3.0 schema.")]
    public void Rows_of_the_0_3_0_schema_survive_the_upgrade_and_the_services_read_them()
    {
    }
}

public sealed class SqliteEntityConcurrencyTests(SqliteDatabase database) : EntityConcurrencySuite(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteEntityDeleteTests(SqliteDatabase database) : EntityDeleteSuite(database), IClassFixture<SqliteDatabase>;
