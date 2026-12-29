using AdminKit.Audit;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace AdminKit.IntegrationTests.Audit;

/// <summary>
/// The retention job: it runs as the runtime role, deletes in batches through the delete trigger,
/// and records each batch in the unit of its delete.
/// </summary>
public sealed class AuditRetentionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string OldRows = "SELECT count(*) FROM admin.audit_entries WHERE action = 'tests.old'";
    private const string RetentionRows = "SELECT count(*) FROM admin.audit_entries WHERE action = 'audit.retention'";

    [Fact]
    public async Task Deletes_only_the_entries_older_than_the_setting_and_records_the_batch()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        var young = await db.InsertOldAsync(100);
        await db.InsertOldAsync(200);
        await db.InsertOldAsync(400);
        using var host = Host(db, 180);

        Assert.True(await Retention(host).RunOnceAsync(default));

        Assert.Equal(young.ToString(System.Globalization.CultureInfo.InvariantCulture), await Sql.ScalarAsync(db.Superuser, "SELECT string_agg(id::text, ',') FROM admin.audit_entries WHERE action = 'tests.old'"));
        Assert.Equal(
            "system|system:audit-retention|system:audit-retention|audit|audit|succeeded|2|180|t",
            await Sql.ScalarAsync(db.Superuser, """
                SELECT concat_ws('|', actor_kind, actor_id, actor_name, module, target_type, outcome,
                                 after->>'deleted', after->>'olderThanDays',
                                 target_id IS NULL AND ip IS NULL AND (after->>'cutoff')::timestamptz BETWEEN now() - interval '181 days' AND now() - interval '179 days')
                FROM admin.audit_entries WHERE action = 'audit.retention'
                """));
    }

    [Fact]
    public async Task With_90_days_an_entry_of_89_days_stays()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(89);
        await db.InsertOldAsync(91);
        using var host = Host(db, 90);

        await Retention(host).RunOnceAsync(default);

        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, OldRows));
        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, RetentionRows));
    }

    [Fact]
    public async Task A_misconfigured_setting_below_90_days_never_deletes_an_entry_newer_than_90_days()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(30);
        await db.InsertOldAsync(60);
        await db.InsertOldAsync(100);
        using var host = Host(db, 180);

        // The validator rejects the value at start; the job must hold the floor also when a value gets past it.
        host.Services.GetRequiredService<IOptions<AdminKitOptions>>().Value.Audit.RetentionDays = 30;
        await Retention(host).RunOnceAsync(default);

        Assert.Equal(2L, await Sql.ScalarAsync(db.Superuser, OldRows));
        Assert.Equal("1|90", await Sql.ScalarAsync(db.Superuser, "SELECT concat_ws('|', after->>'deleted', after->>'olderThanDays') FROM admin.audit_entries WHERE action = 'audit.retention'"));
    }

    [Fact]
    public async Task More_than_one_batch_writes_one_entry_per_batch_and_every_deletion_is_recorded()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(200, 12_000);
        using var host = Host(db, 180);

        await Retention(host).RunOnceAsync(default);

        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, OldRows));
        Assert.Equal("3|12000", await Sql.ScalarAsync(db.Superuser,
            "SELECT concat_ws('|', count(*), sum((after->>'deleted')::int)) FROM admin.audit_entries WHERE action = 'audit.retention'"));
    }

    [Fact]
    public async Task A_crash_between_batches_leaves_every_deletion_recorded()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(200, 12_000);
        using var host = Host(db, 180);
        using var crash = new CancellationTokenSource();

        // The first batch commits; the run stops before the next batch, as a crash or a stop would.
        Retention(host).BatchCommitted = _ => crash.Cancel();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Retention(host).RunOnceAsync(crash.Token));
        }
        finally
        {
            Retention(host).BatchCommitted = null;
        }

        Assert.Equal(12_000L - AdminAuditRetentionService.BatchSize, await Sql.ScalarAsync(db.Superuser, OldRows));
        Assert.Equal($"1|{AdminAuditRetentionService.BatchSize}", await Sql.ScalarAsync(db.Superuser,
            "SELECT concat_ws('|', count(*), sum((after->>'deleted')::int)) FROM admin.audit_entries WHERE action = 'audit.retention'"));
    }

    [Fact]
    public async Task A_batch_whose_entry_cannot_be_written_rolls_back_and_deletes_nothing()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(200, 3);
        await Sql.ExecAsync(db.Owner, $"REVOKE INSERT ON admin.audit_entries FROM \"{db.RuntimeRole}\"");
        using var host = Host(db, 180);

        await Assert.ThrowsAnyAsync<Exception>(() => Retention(host).RunOnceAsync(default));

        Assert.Equal(3L, await Sql.ScalarAsync(db.Superuser, OldRows));
    }

    [Fact]
    public async Task A_guard_error_stops_the_run_and_writes_a_failed_entry()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(200);

        // A trigger floor above the setting: the delete trigger refuses the batch.
        var guard = (string)(await Sql.ScalarAsync(db.Owner, "SELECT pg_get_functiondef('admin.audit_entries_guard'::regproc)"))!;
        await Sql.ExecAsync(db.Owner, guard.Replace("interval '90 days'", "interval '400 days'", StringComparison.Ordinal));
        using var host = Host(db, 180);

        await Retention(host).RunOnceAsync(default);

        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, OldRows));
        Assert.Equal("failed|guard|system:audit-retention", await Sql.ScalarAsync(db.Superuser,
            "SELECT concat_ws('|', outcome, reason, actor_id) FROM admin.audit_entries WHERE action = 'audit.retention'"));
    }

    [Fact]
    public async Task Nothing_to_delete_writes_no_entry()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(10);
        using var host = Host(db, 180);

        Assert.True(await Retention(host).RunOnceAsync(default));

        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, OldRows));
        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, RetentionRows));
    }

    [Fact]
    public async Task Without_a_setting_the_job_deletes_nothing()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(4000);
        using var host = Host(db, null);

        Assert.False(await Retention(host).RunOnceAsync(default));

        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, OldRows));
    }

    [Fact]
    public async Task A_second_instance_skips_the_run_while_another_holds_the_lock()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(200);
        using var host = Host(db, 180);
        await using var other = new NpgsqlConnection(db.Runtime);
        await other.OpenAsync();
        await using (var take = new NpgsqlCommand($"SELECT pg_advisory_lock({AdminAuditRetentionService.LockKey})", other))
        {
            await take.ExecuteScalarAsync();
        }

        Assert.False(await Retention(host).RunOnceAsync(default));
        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, OldRows));

        await using (var release = new NpgsqlCommand($"SELECT pg_advisory_unlock({AdminAuditRetentionService.LockKey})", other))
        {
            await release.ExecuteScalarAsync();
        }

        Assert.True(await Retention(host).RunOnceAsync(default));
        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, OldRows));
    }

    [Fact]
    public async Task The_hosted_job_runs_5_minutes_after_start_and_then_every_24_hours()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await db.InsertOldAsync(200);
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var host = Host(db, 180, time);
        var job = Retention(host);
        await job.StartAsync(default);
        try
        {
            // The job never runs before its delay; it can run later when it starts its timer late.
            var minutes = await AdvanceUntilAsync(time, TimeSpan.FromMinutes(1), 20, async () => (long)(await Sql.ScalarAsync(db.Superuser, OldRows))! == 0);
            Assert.InRange(minutes, 5, 20);

            await db.InsertOldAsync(200);
            var hours = await AdvanceUntilAsync(time, TimeSpan.FromHours(1), 60, async () => (long)(await Sql.ScalarAsync(db.Superuser, OldRows))! == 0);
            Assert.InRange(hours, 24, 60);
        }
        finally
        {
            await job.StopAsync(default);
        }
    }

    private static IHost Host(AuditDatabase db, int? days, TimeProvider? time = null) =>
        AdminKitHosts.Build(
            o =>
            {
                o.UsePostgreSql(db.Runtime);
                o.Audit.RetentionDays = days;
            },
            services =>
            {
                if (time is not null)
                {
                    services.AddSingleton(time);
                }
            });

    private static AdminAuditRetentionService Retention(IHost host) => host.Services.GetRequiredService<AdminAuditRetentionService>();

    /// <summary>Advances the clock one step at a time until the condition holds; returns the number of steps.</summary>
    private static async Task<int> AdvanceUntilAsync(FakeTimeProvider time, TimeSpan step, int maxSteps, Func<Task<bool>> condition)
    {
        for (var i = 1; i <= maxSteps; i++)
        {
            time.Advance(step);

            // Real time for the job to run the step that is due (database round trips).
            for (var wait = 0; wait < 20; wait++)
            {
                if (await condition())
                {
                    return i;
                }

                await Task.Delay(50);
            }
        }

        return int.MaxValue;
    }
}
