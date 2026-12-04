using System.Text.Json;
using AdminKit.Audit;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace AdminKit.IntegrationTests.Audit;

/// <summary><see cref="IAdminAuditLog.WriteAsync"/>: the entry commits or rolls back with its change.</summary>
public sealed class AuditWriteTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Entry_commits_with_its_change_and_stores_the_redacted_values()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UseNpgsql(db.Runtime));

        await InUnitAsync(host, async (log, ct) =>
        {
            await AddSettingAsync(host, "a", ct);
            await log.WriteAsync(
                new AdminAuditEntry("orders.refund", "order", "42", new { Status = "paid", ApiKey = "key-1" }, new { Status = "refunded" }, "customer request"),
                ct);
        });

        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.settings"));
        Assert.Equal(
            "anonymous|anonymous|anonymous|orders.refund|orders|order|42|succeeded|customer request",
            await Sql.ScalarAsync(db.Superuser, "SELECT concat_ws('|', actor_kind, actor_id, actor_name, action, module, target_type, target_id, outcome, reason) FROM admin.audit_entries"));
        var before = JsonDocument.Parse((string)(await Sql.ScalarAsync(db.Superuser, "SELECT before::text FROM admin.audit_entries"))!).RootElement;
        Assert.Equal("paid", before.GetProperty("Status").GetString());
        Assert.Equal("***", before.GetProperty("ApiKey").GetString());
        Assert.Equal("refunded", await Sql.ScalarAsync(db.Superuser, "SELECT after->>'Status' FROM admin.audit_entries"));
        Assert.Equal(true, await Sql.ScalarAsync(db.Superuser, "SELECT occurred_at > now() - interval '1 minute' AND ip IS NULL AND attempt_id IS NULL AND correlation_id <> '' FROM admin.audit_entries"));
    }

    [Fact]
    public async Task Work_that_throws_after_the_write_leaves_no_entry_and_no_change()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UseNpgsql(db.Runtime));

        await Assert.ThrowsAsync<TimeoutException>(() => InUnitAsync(host, async (log, ct) =>
        {
            await AddSettingAsync(host, "a", ct);
            await log.WriteAsync(new AdminAuditEntry("orders.refund", "order", "42"), ct);
            throw new TimeoutException("after the write");
        }));

        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.settings"));
        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries"));
    }

    [Fact]
    public async Task Failed_insert_rolls_back_the_change_too()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await Sql.ExecAsync(db.Owner, $"REVOKE INSERT ON admin.audit_entries FROM \"{db.RuntimeRole}\"");
        using var host = AdminKitHosts.Build(o => o.UseNpgsql(db.Runtime));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => InUnitAsync(host, async (log, ct) =>
        {
            await AddSettingAsync(host, "a", ct);
            await log.WriteAsync(new AdminAuditEntry("orders.refund", "order", "42"), ct);
        }));

        Assert.Equal("42501", Assert.IsType<PostgresException>(ex.InnerException).SqlState);
        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.settings"));
    }

    [Fact]
    public async Task Entry_that_is_not_valid_rolls_back_the_change()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UseNpgsql(db.Runtime));

        await Assert.ThrowsAsync<ArgumentException>(() => InUnitAsync(host, async (log, ct) =>
        {
            await AddSettingAsync(host, "a", ct);
            await log.WriteAsync(new AdminAuditEntry("Orders.Refund", "order", "42"), ct);
        }));

        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.settings"));
    }

    [Fact]
    public async Task Write_without_a_unit_throws_and_writes_nothing()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UseNpgsql(db.Runtime));
        using var scope = host.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<IAdminAuditLog>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => log.WriteAsync(new AdminAuditEntry("orders.refund", "order", "42")));
        await Assert.ThrowsAsync<ArgumentException>(() => log.WriteAsync(new AdminAuditEntry("orders.refund", "order", "42") { Outcome = AdminAuditOutcome.Attempted }));

        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries"));
    }

    // Spike S1: the insert sends no id and no time; EF Core reads both back from the database.
    [Fact]
    public async Task Insert_sends_no_id_and_reads_the_database_id_and_time_back()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UseNpgsql(db.Runtime));
        var unit = host.Services.GetRequiredService<IAdminUnitOfWork>();
        var factory = host.Services.GetRequiredService<AdminDbContextFactory>();
        var row = new AdminAuditEntryRow
        {
            ActorKind = "system",
            ActorId = "system:test",
            ActorName = "system:test",
            Action = "tests.write",
            Module = "tests",
            TargetType = "test",
            Outcome = "succeeded",
            CorrelationId = "c",
        };

        var transactionTime = await unit.ExecuteAsync(async ct =>
        {
            await using var context = await factory.CreateAsync(ct);
            context.AuditEntries.Add(row);
            await context.SaveChangesAsync(ct);
            return await context.Database.SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"").SingleAsync(ct);
        });

        Assert.Equal(await Sql.ScalarAsync(db.Superuser, "SELECT id FROM admin.audit_entries"), row.Id);
        Assert.Equal(transactionTime, row.OccurredAt);
    }

    [Fact]
    public async Task Down_removes_the_triggers_the_function_and_the_table()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        await using var context = new AdminKitDbContext(AdminKitDbContextOptions.Create(b => b.UseNpgsql(db, AdminKitDbContextOptions.ConfigureNpgsql), null));
        var migrations = context.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(m => m.EndsWith("_Audit", StringComparison.Ordinal)) - 1];

        await context.GetService<IMigrator>().MigrateAsync(before);

        Assert.False(await Sql.TableExistsAsync(db, "admin.audit_entries"));
        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM pg_proc WHERE proname = 'audit_entries_guard'"));
        await context.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(4L, await Sql.ScalarAsync(db, "SELECT count(*) FROM pg_trigger WHERE tgrelid = 'admin.audit_entries'::regclass"));
    }

    private static async Task InUnitAsync(IHost host, Func<IAdminAuditLog, CancellationToken, Task> work)
    {
        using var scope = host.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<IAdminAuditLog>();
        await host.Services.GetRequiredService<IAdminUnitOfWork>().ExecuteAsync(async ct =>
        {
            await work(log, ct);
            return true;
        });
    }

    private static async Task AddSettingAsync(IHost host, string key, CancellationToken cancellationToken)
    {
        await using var context = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync(cancellationToken);
        context.Settings.Add(new AdminSetting { Key = key, Value = "{}", UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "system:test" });
        await context.SaveChangesAsync(cancellationToken);
    }
}
