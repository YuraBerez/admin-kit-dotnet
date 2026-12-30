using AdminKit.Database.Tests;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.IntegrationTests.Database;

/// <summary>The shared database suites on PostgreSQL (one container for each test class).</summary>
public sealed class PostgresDatabase : IAdminDatabase, IAsyncLifetime
{
    private readonly PostgresFixture _postgres = new();

    public string Name => "PostgreSQL";

    public bool HasRoles => true;

    public bool ParallelWriters => true;

    public Task InitializeAsync() => _postgres.InitializeAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync();

    public Task<string> CreateDatabaseAsync() => _postgres.CreateDatabaseAsync();

    public void Use(AdminKitOptions options, string connectionString) => options.UsePostgreSql(connectionString);

    public void UseHost(DbContextOptionsBuilder builder, string connectionString) => builder.UseNpgsql(connectionString);
}

public sealed class PostgresMigrationTests(PostgresDatabase database) : MigrationSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresUnitOfWorkTests(PostgresDatabase database) : UnitOfWorkSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresAuditTests(PostgresDatabase database) : AuditSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresErrorTests(PostgresDatabase database) : ErrorSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresSearchTests(PostgresDatabase database) : SearchSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresFeatureFlagTests(PostgresDatabase database) : FeatureFlagSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresQuizTests(PostgresDatabase database) : QuizSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresChallengeTests(PostgresDatabase database) : ChallengeSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresDashboardLayoutTests(PostgresDatabase database) : DashboardLayoutSuite(database), IClassFixture<PostgresDatabase>;
public sealed class PostgresEntityConcurrencyTests(PostgresDatabase database) : EntityConcurrencySuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresEntityDeleteTests(PostgresDatabase database) : EntityDeleteSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresSessionTests(PostgresDatabase database) : SessionSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresMcpTokenTests(PostgresDatabase database) : McpTokenSuite(database), IClassFixture<PostgresDatabase>;

public sealed class PostgresUpgradeTests(PostgresDatabase database) : UpgradeSuite(database), IClassFixture<PostgresDatabase>
{
    [Fact]
    public Task Rows_of_the_0_3_0_schema_survive_the_upgrade_and_the_services_read_them() => UpgradeAsync("0.3.0", "Audit");
}
