using System.Data.Common;
using System.Net;
using AdminKit.Audit;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AdminKit.Data;

/// <summary>
/// SQLite, for small or local hosts (ADR-0012). SQLite has one write lock for each database file:
/// the unit of work starts each transaction with <c>BEGIN IMMEDIATE</c>, so it holds the write lock,
/// and row, session and transaction locks are not needed. There are no schemas (tables get the prefix
/// <c>admin_</c>) and no roles: the guard triggers stop bugs, not a process that can write the file.
/// </summary>
internal sealed class SqliteDialect : AdminDbDialect
{
    /// <summary>The prefix of every AdminKit table (SQLite has no schemas).</summary>
    internal const string TablePrefix = "admin_";

    /// <summary>The database time in UTC microseconds since the Unix epoch (millisecond resolution).</summary>
    internal const string NowSql = "CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)";

    /// <summary>The names of the audit guard triggers.</summary>
    internal static readonly string[] GuardTriggers = ["admin_audit_entries_update", "admin_audit_entries_delete"];

    private const string RightsSql = """
        SELECT (SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'admin_audit_entries'),
               (SELECT count(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'admin_audit_entries'
                  AND name IN ('admin_audit_entries_update', 'admin_audit_entries_delete'))
        """;

    private static SqliteDialect? _instance;

    /// <summary>The dialect. Made on first use, so a version difference throws to the caller.</summary>
    internal static SqliteDialect Instance => _instance ??= new SqliteDialect();

    internal override string Name => "SQLite";

    internal override string OptionsMethod => "UseSqlite";

    internal override string ConnectionStringName => "SQLite";

    internal override bool HasRoles => false;

    internal override bool EnforcesAuditGuard => false;

    internal override DbDataSource CreateDataSource(string connectionString) => SqliteFactory.Instance.CreateDataSource(WithForeignKeys(connectionString));

    internal override DbConnection CreateConnection(string connectionString) => new SqliteConnection(WithForeignKeys(connectionString));

    internal override bool IsConnectionString(string value)
    {
        try
        {
            _ = new SqliteConnectionStringBuilder(value);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    internal override string? UserName(string connectionString) => null;

    internal override void UseProvider(DbContextOptionsBuilder builder, DbConnection connection) => builder.UseSqlite(connection, Configure);

    internal override void UseProvider(DbContextOptionsBuilder builder, DbDataSource dataSource) => builder.UseSqlite(dataSource.ConnectionString, Configure);

    internal override void UseProvider(DbContextOptionsBuilder builder, string connectionString) => builder.UseSqlite(WithForeignKeys(connectionString), Configure);

    // EF Core cannot compare or order DateTimeOffset on SQLite (TEXT). Every time is an INTEGER of
    // UTC microseconds: columns, LINQ constants and parameters all convert the same way.
    internal override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTimeOffset>().HaveConversion<SqliteTimeConverter>();
        builder.DefaultTypeMapping<DateTimeOffset>().HasConversion<SqliteTimeConverter>();
    }

    internal override void ConfigureModel(ModelBuilder builder)
    {
        // No schemas: the prefix keeps the AdminKit tables apart from the host's tables in one file.
        builder.HasDefaultSchema(null);
        foreach (var entity in builder.Model.GetEntityTypes().ToList())
        {
            var table = SnakeCaseNamingConvention.ToSnakeCase(entity.GetTableName()!);
            builder.Entity(entity.ClrType).ToTable(TablePrefix + table, (string?)null);
        }

        builder.Entity<AdminSetting>().ToTable(t => t.HasCheckConstraint("ck_settings_value_json", "json_valid(value)"));
        builder.Entity<AdminFeatureFlagOverride>().ToTable(t => t.HasCheckConstraint("ck_feature_flag_overrides_value_schema_json", "value_schema IS NULL OR json_valid(value_schema)"));
        builder.Entity<AdminQuizStep>().ToTable(t => t.HasCheckConstraint("ck_quiz_steps_payload_json", "json_valid(payload)"));
        builder.Entity<AdminQuizSnapshot>().ToTable(t => t.HasCheckConstraint("ck_quiz_snapshots_content_json", "json_valid(content)"));
        builder.Entity<AdminQuizSession>().ToTable(t => t.HasCheckConstraint("ck_quiz_sessions_answers_json", "json_valid(answers)"));
        builder.Entity<AdminChallengeDay>().ToTable(t => t.HasCheckConstraint("ck_challenge_days_payload_json", "json_valid(payload)"));
        builder.Entity<AdminChallengeSnapshot>().ToTable(t => t.HasCheckConstraint("ck_challenge_snapshots_content_json", "json_valid(content)"));
        builder.Entity<AdminAuditEntryRow>(audit =>
        {
            audit.ToTable(t =>
            {
                // GLOB keeps the characters and the first letter; the writer checks the full rule.
                t.HasCheckConstraint("ck_audit_entries_action", "action GLOB '[a-z]*.[a-z]*' AND action NOT GLOB '*[^a-z0-9_.]*' AND action NOT GLOB '*.' AND action NOT GLOB '*..*'");
                t.HasCheckConstraint("ck_audit_entries_before_json", "before IS NULL OR json_valid(before)");
                t.HasCheckConstraint("ck_audit_entries_after_json", "after IS NULL OR json_valid(after)");
            });
            audit.Property(e => e.OccurredAt).HasDefaultValueSql(NowSql);
            audit.Property(e => e.Ip).HasConversion(AdminIpBytes.Converter);
        });
    }

    // BEGIN IMMEDIATE holds the write lock of the file: a plain read is enough.
    internal override IQueryable<T> ForUpdate<T>(DbContext context, params (string Column, object Value)[] filters)
    {
        var sql = AdminTables.Select<T>(context, filters);
        return context.Set<T>().FromSqlRaw(sql, AdminTables.Values(filters));
    }

    internal override async Task<DateTimeOffset> AuditCutoffAsync(DbContext context, int days, CancellationToken cancellationToken)
    {
        var microseconds = await context.Database
            .SqlQuery<long>($"SELECT CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER) - {days} * 86400000000 AS \"Value\"")
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        return SqliteTimeConverter.FromMicroseconds(microseconds);
    }

    internal override IQueryable<AdminAuditEntryRow> WhereIpIn(DbContext context, IQueryable<AdminAuditEntryRow> query, IPNetwork network) =>
        AdminIpBytes.WhereIn(context, query, network);

    // EF Core 9 and later lock a migration run on SQLite itself; the retention batches wait for the write lock.
    internal override Task<bool> LockSessionAsync(DbConnection connection, AdminLock adminLock, bool wait, CancellationToken cancellationToken) =>
        Task.FromResult(true);

    internal override Task UnlockSessionAsync(DbConnection connection, AdminLock adminLock, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    internal override Task LockTransactionAsync(DbContext context, AdminLock adminLock, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    internal override Task CheckRuntimeRoleAsync(string connectionString, string role, CancellationToken cancellationToken) =>
        throw new NotSupportedException("SQLite has no database roles.");

    internal override Task GrantRuntimeRightsAsync(string connectionString, string role, CancellationToken cancellationToken) =>
        throw new NotSupportedException("SQLite has no database roles.");

    internal override async Task<AdminAuditRights> ReadAuditRightsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = RightsSql;
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

                // A table without its guard triggers counts as missing: run the migrations again.
                var exists = reader.GetInt64(0) == 1 && reader.GetInt64(1) == GuardTriggers.Length;
                return new AdminAuditRights(exists, exists, CanUpdate: false, OwnerRights: false);
            }
        }
    }

    /// <summary>The unit of work opens its connections itself, so EF Core does not turn on the foreign keys.</summary>
    internal static string WithForeignKeys(string connectionString) =>
        new SqliteConnectionStringBuilder(connectionString) { ForeignKeys = true }.ToString();

    private static void Configure(SqliteDbContextOptionsBuilder sqlite) =>
        sqlite.MigrationsHistoryTable(TablePrefix + "migrations_history")
            .MigrationsAssembly(typeof(SqliteDialect).Assembly.GetName().Name);
}

/// <summary>A time as UTC microseconds since the Unix epoch: sortable and comparable as an INTEGER.</summary>
internal sealed class SqliteTimeConverter() : ValueConverter<DateTimeOffset, long>(v => ToMicroseconds(v), v => FromMicroseconds(v))
{
    /// <summary>The microseconds of <paramref name="value"/>, rounded down (as PostgreSQL keeps microseconds).</summary>
    public static long ToMicroseconds(DateTimeOffset value)
    {
        var ticks = value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        return Math.DivRem(ticks, 10, out var rest) - (rest < 0 ? 1 : 0);
    }

    /// <summary>The UTC time of <paramref name="microseconds"/>.</summary>
    public static DateTimeOffset FromMicroseconds(long microseconds) => DateTimeOffset.UnixEpoch.AddTicks(microseconds * 10);
}
