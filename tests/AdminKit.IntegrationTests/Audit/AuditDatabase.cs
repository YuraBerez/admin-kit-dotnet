using AdminKit.IntegrationTests.Infrastructure;
using Npgsql;

namespace AdminKit.IntegrationTests.Audit;

/// <summary>
/// A database with two roles, as the architecture recommends: the owner migrates, and the runtime
/// role got its rights from <c>migrate --grant-to</c>. The tamper tests connect as the runtime role.
/// </summary>
internal sealed record AuditDatabase(string Superuser, string Owner, string Runtime, string OwnerRole, string RuntimeRole)
{
    public const string InsertSql = """
        INSERT INTO admin.audit_entries (actor_kind, actor_id, actor_name, action, module, target_type, outcome, correlation_id)
        VALUES ('system', 'system:test', 'system:test', 'tests.seed', 'tests', 'test', 'succeeded', 'c')
        """;

    public static async Task<AuditDatabase> CreateAsync(PostgresFixture postgres)
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var runtime = await postgres.CreateRoleAsync("runtime");
        var db = await postgres.CreateDatabaseAsync(owner);
        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, owner)), "admin-kit", "migrate", "--grant-to", runtime);
        Assert.True(result.ExitCode == 0, result.Error);
        return new AuditDatabase(db, postgres.As(db, owner), postgres.As(db, runtime), owner, runtime);
    }

    /// <summary>Inserts an entry of <paramref name="daysAgo"/> days as the superuser with the triggers off for the session.</summary>
    public async Task<long> InsertOldAsync(int daysAgo)
    {
        await using var connection = new NpgsqlConnection(Superuser);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SET session_replication_role = replica;
            INSERT INTO admin.audit_entries (occurred_at, actor_kind, actor_id, actor_name, action, module, target_type, outcome, correlation_id)
            VALUES (now() - make_interval(days => @days), 'system', 'system:test', 'system:test', 'tests.old', 'tests', 'test', 'succeeded', 'c')
            RETURNING id;
            """,
            connection);
        command.Parameters.AddWithValue("days", daysAgo);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Inserts <paramref name="count"/> entries of <paramref name="daysAgo"/> days as the superuser with the triggers off.</summary>
    public async Task InsertOldAsync(int daysAgo, int count)
    {
        await using var connection = new NpgsqlConnection(Superuser);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SET session_replication_role = replica;
            INSERT INTO admin.audit_entries (occurred_at, actor_kind, actor_id, actor_name, action, module, target_type, outcome, correlation_id)
            SELECT now() - make_interval(days => @days), 'system', 'system:test', 'system:test', 'tests.old', 'tests', 'test', 'succeeded', 'c'
            FROM generate_series(1, @count);
            """,
            connection);
        command.Parameters.AddWithValue("days", daysAgo);
        command.Parameters.AddWithValue("count", count);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a statement and returns the SQLSTATE of its error, or null when it succeeds.</summary>
    public static async Task<string?> ErrorOfAsync(string connectionString, string sql)
    {
        try
        {
            await Sql.ExecAsync(connectionString, sql);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
    }
}
