using AdminKit.Audit;
using AdminKit.Data;
using AdminKit.Database.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Sqlite.IntegrationTests;

/// <summary>What only SQLite does: no schema, no roles, times as integers, triggers that a file writer can drop.</summary>
public sealed class SqliteTests(SqliteDatabase database) : IClassFixture<SqliteDatabase>
{
    [Fact]
    public async Task Tables_have_the_admin_prefix_and_no_schema()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        await using var context = await host.ContextAsync();

        Assert.All(context.Model.GetEntityTypes(), e =>
        {
            Assert.Null(e.GetSchema());
            Assert.StartsWith("admin_", e.GetTableName(), StringComparison.Ordinal);
        });
        Assert.Contains("admin_audit_entries", await TablesAsync(host.ConnectionString));
        Assert.Contains("admin_migrations_history", await TablesAsync(host.ConnectionString));
    }

    [Fact]
    public async Task Grant_to_a_role_is_refused_on_the_command_line_and_in_the_options()
    {
        using var host = await DatabaseHost.CreateAsync(database, migrate: false);

        var (code, error) = await host.RunAsync("migrate", "--grant-to", "runtime");
        var options = new AdminKitOptions { TotpIssuer = "x", MigrationsGrantTo = "runtime", MigrationsConnectionString = host.ConnectionString }.UseSqlite(host.ConnectionString);
        var result = new Hosting.AdminKitOptionsValidator().Validate(null, options);

        Assert.Equal(2, code);
        Assert.Contains("no database roles", error, StringComparison.Ordinal);
        Assert.Contains(result.Failures!, f => f.Contains("SQLite has no database roles", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Start_check_fails_when_a_guard_trigger_is_missing()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        await host.Get<IAdminAuditStartCheck>().CheckAsync(CancellationToken.None);

        await using (var connection = new SqliteConnection(host.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DROP TRIGGER admin_audit_entries_delete";
            await command.ExecuteNonQueryAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Get<IAdminAuditStartCheck>().CheckAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Times_are_sortable_integers_also_before_1970_and_after_9000()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        DateTimeOffset[] times =
        [
            new(9001, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(1969, 12, 31, 23, 59, 59, 999, TimeSpan.Zero).AddTicks(9),
            new(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(2)),
            new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero),
        ];
        await host.InUnitAsync(async (c, ct) =>
        {
            c.Settings.AddRange(times.Select((t, i) => new AdminSetting { Key = $"k{i}", Value = "{}", UpdatedAt = t, UpdatedBy = "system:test" }));
            return await c.SaveChangesAsync(ct);
        });

        await using var context = await host.ContextAsync();
        var read = await context.Settings.OrderBy(s => s.UpdatedAt).Select(s => s.UpdatedAt).ToListAsync();
        var after1970 = await context.Settings.CountAsync(s => s.UpdatedAt > DateTimeOffset.UnixEpoch);

        Assert.Equal(times.OrderBy(t => t).Select(t => SqliteTimeConverter.FromMicroseconds(SqliteTimeConverter.ToMicroseconds(t))), read);
        Assert.Equal(2, after1970);
        Assert.Equal(TimeSpan.Zero, read[0].Offset);
    }

    [Fact]
    public void Converter_keeps_microseconds_and_rounds_down()
    {
        var time = new DateTimeOffset(1969, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(-1);

        Assert.Equal(-1_000_001, SqliteTimeConverter.ToMicroseconds(time));
        Assert.Equal(time.AddTicks(-9), SqliteTimeConverter.FromMicroseconds(SqliteTimeConverter.ToMicroseconds(time)));
    }

    [Fact]
    public async Task Dialect_reports_no_roles_and_no_enforced_guard()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var dialect = host.Get<IOptions<AdminKitOptions>>().Value.Dialect!;

        Assert.False(dialect.HasRoles);
        Assert.False(dialect.EnforcesAuditGuard);
        await host.Get<IAdminAuditStartCheck>().CheckAsync(CancellationToken.None);
    }

    private static async Task<List<string>> TablesAsync(string connectionString)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
