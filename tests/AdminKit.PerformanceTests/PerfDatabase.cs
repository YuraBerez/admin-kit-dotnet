using Npgsql;
using Testcontainers.PostgreSql;

namespace AdminKit.PerformanceTests;

/// <summary>One PostgreSQL container with a large seeded database. The sizes come from environment variables.</summary>
public sealed class PerfDatabase : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public int Users { get; } = Size("ADMINKIT_PERF_USERS", 100_000);

    public int Orders { get; } = Size("ADMINKIT_PERF_ORDERS", 50_000);

    public int AuditEntries { get; } = Size("ADMINKIT_PERF_AUDIT", 100_000);

    public string ConnectionString { get; private set; } = string.Empty;

    private static int Size(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) && value > 0 ? value : fallback;

    public async Task InitializeAsync()
    {
        if (!PerfFactAttribute.Enabled)
        {
            // The test is skipped: no container, no Docker needed.
            return;
        }

        await _container.StartAsync();
        var name = "perf_" + Guid.NewGuid().ToString("N");
        var created = await _container.ExecScriptAsync($"CREATE DATABASE {name};");
        if (created.ExitCode != 0)
        {
            throw new InvalidOperationException(created.Stderr);
        }

        ConnectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = name }.ConnectionString;
    }

    public Task DisposeAsync() => PerfFactAttribute.Enabled ? _container.DisposeAsync().AsTask() : Task.CompletedTask;

    /// <summary>Runs SQL on the seeded database (the seed, an index, ANALYZE).</summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Seeds users, orders and audit entries with generate_series (after the host and AdminKit tables exist).</summary>
    public Task SeedAsync() => ExecuteAsync($"""
        INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed", "SecurityStamp", "ConcurrencyStamp",
            "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "LockoutEnd", "CreatedAt", "LastSignInAt")
        SELECT 'u' || i, 'user' || i, 'USER' || i, 'user' || i || '@example.com', 'USER' || i || '@EXAMPLE.COM', i % 10 < 7, 'stamp', 'stamp',
            false, false, true, 0,
            CASE WHEN i % 100 = 0 THEN TIMESTAMPTZ '9999-12-31 23:59:59+00' END,
            now() - (i % 400) * interval '1 day' - (i % 86400) * interval '1 second',
            CASE WHEN i % 3 <> 0 THEN now() - (i % 60) * interval '1 day' END
        FROM generate_series(1, {Users}) AS i;

        INSERT INTO "Orders" ("Id", "Customer", "Status", "PlacedAt")
        SELECT i, 'customer ' || (i % 5000), (ARRAY['new', 'paid', 'shipped', 'closed'])[i % 4 + 1], now() - (i % 900) * interval '1 hour'
        FROM generate_series(1, {Orders}) AS i;

        INSERT INTO admin.audit_entries (occurred_at, actor_kind, actor_id, actor_name, action, module, target_type, target_id, outcome, correlation_id)
        SELECT now() - (({AuditEntries} - i) * interval '1 second'), 'admin', 'a' || (i % 20), 'Admin ' || (i % 20), 'users.customer.update', 'users', 'user', 'u' || i, 'succeeded', 'c' || i
        FROM generate_series(1, {AuditEntries}) AS i;

        ANALYZE;
        """);
}
