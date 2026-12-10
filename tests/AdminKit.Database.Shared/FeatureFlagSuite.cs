using AdminKit.Data;
using AdminKit.FeatureFlags;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.Database.Tests;

/// <summary>
/// The feature flags on one provider (ADR-0014, plan section 12): the table, the write with the lock and
/// the audit, write skew, the poller on rows written directly, a missing table, and two processes.
/// </summary>
public abstract partial class FeatureFlagSuite(IAdminDatabase database)
{
    private const string Reason = "Ticket 42";

    [Fact]
    public async Task Table_checks_refuse_a_wrong_kind_type_or_schema()
    {
        using var host = await DatabaseHost.CreateAsync(database);

        await Assert.ThrowsAsync<DbUpdateException>(() => InsertAsync(host, Row("A:B", kind: "dynamic")));
        await Assert.ThrowsAsync<DbUpdateException>(() => InsertAsync(host, Row("A:B", type: "date")));
        await Assert.ThrowsAsync<DbUpdateException>(() => InsertAsync(host, Row("A:B", kind: "other")));
        await Assert.ThrowsAsync<DbUpdateException>(() => InsertAsync(host, Row("A:B", kind: "dynamic", schema: "not json")));
        await InsertAsync(host, Row("A:B", kind: "dynamic", schema: "{\"type\":\"bool\"}"));
    }

    // FF2, FF4, FF9
    [Fact]
    public async Task Set_and_reset_write_the_row_and_the_audit_entry_together_and_apply_at_once()
    {
        using var host = await FlagsHostAsync();
        var configuration = host.Get<IConfiguration>();

        var set = await WithServiceAsync(host, s => s.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None));

        Assert.Equal(FlagChangeStatus.Saved, set.Status);
        Assert.Equal("true", configuration["Checkout:NewFlow"]);
        await using (var context = await host.ContextAsync())
        {
            var row = await context.FeatureFlagOverrides.SingleAsync();
            Assert.Equal(("Checkout:NewFlow", "declared", "bool", "true", 1, Reason), (row.Key, row.Kind, row.ValueType, row.Value, row.Version, row.Reason));
            var entry = await context.AuditEntries.SingleAsync(e => e.Action == "flags.set");
            Assert.Equal(("feature_flag", "Checkout:NewFlow", Reason), (entry.TargetType, entry.TargetId, entry.Reason));
            Assert.Contains("\"false\"", entry.Before, StringComparison.Ordinal);
            Assert.Contains("\"Override\"", entry.After, StringComparison.Ordinal);
        }

        var list = await WithServiceAsync(host, s => s.ListAsync(CancellationToken.None));
        Assert.Equal(FlagSource.Override, list.Rows.Single(r => r.Declaration.Key == "Checkout:NewFlow").Source);

        var reset = await WithServiceAsync(host, s => s.ResetAsync("Checkout:NewFlow", 1, Reason, false, CancellationToken.None));

        Assert.Equal(FlagChangeStatus.Saved, reset.Status);
        Assert.Equal("false", configuration["Checkout:NewFlow"]);
        await using (var context = await host.ContextAsync())
        {
            Assert.Empty(await context.FeatureFlagOverrides.ToListAsync());
            Assert.Equal(1, await context.AuditEntries.CountAsync(e => e.Action == "flags.reset"));
        }
    }

    // Review #97: the change is committed; a reload listener that throws must not turn it into an error.
    [Fact]
    public async Task A_failing_reload_listener_after_the_commit_still_gives_Saved()
    {
        using var host = await FlagsHostAsync();
        var configuration = host.Get<IConfiguration>();
        using var listener = Microsoft.Extensions.Primitives.ChangeToken.OnChange(configuration.GetReloadToken, () => throw new InvalidOperationException("host listener"));

        var set = await WithServiceAsync(host, s => s.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None));

        Assert.Equal(FlagChangeStatus.Saved, set.Status);
        Assert.Equal("true", configuration["Checkout:NewFlow"]);
        await using var context = await host.ContextAsync();
        Assert.Equal("true", (await context.FeatureFlagOverrides.SingleAsync()).Value);
    }

    [Fact]
    public async Task An_audit_failure_rolls_the_row_back()
    {
        using var host = await FlagsHostAsync(extra: s => s.AddScoped<IAdminAuditLog, FailingAuditLog>());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            WithServiceAsync(host, s => s.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None)));

        await using var context = await host.ContextAsync();
        Assert.Empty(await context.FeatureFlagOverrides.ToListAsync());
    }

    // FF20
    [Fact]
    public async Task A_second_set_with_the_old_version_is_a_conflict()
    {
        using var host = await FlagsHostAsync();
        await WithServiceAsync(host, s => s.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None));

        var stale = await WithServiceAsync(host, s => s.SetAsync("Checkout:NewFlow", "false", null, Reason, false, CancellationToken.None));
        var fresh = await WithServiceAsync(host, s => s.SetAsync("Checkout:NewFlow", "false", 1, Reason, false, CancellationToken.None));

        Assert.Equal(FlagChangeStatus.Conflict, stale.Status);
        Assert.Equal(FlagChangeStatus.Saved, fresh.Status);
        await using var context = await host.ContextAsync();
        Assert.Equal(2, (await context.FeatureFlagOverrides.SingleAsync()).Version);
    }

    // FF26: admin A turns suggestions off while admin B turns the new flow on. Each check sees the old
    // value of the other key; the lock and the version set check stop the second write.
    [Fact]
    public async Task Write_skew_on_two_keys_gives_one_save_and_one_conflict()
    {
        using var host = await FlagsHostAsync(lower: new() { ["Search:Suggestions"] = "true" });

        var bResult = (FlagChangeStatus?)null;
        var aResult = await WithServiceAsync(host, async a =>
        {
            a.BeforeWrite = async _ =>
            {
                // A passed its checks; B runs fully now, also on the old state.
                bResult = (await WithServiceAsync(host, b => b.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None))).Status;
            };
            return await a.SetAsync("Search:Suggestions", "false", null, Reason, false, CancellationToken.None);
        });

        Assert.Equal(FlagChangeStatus.Saved, bResult);
        Assert.Equal(FlagChangeStatus.Conflict, aResult.Status);
        await using var context = await host.ContextAsync();
        Assert.Equal(["Checkout:NewFlow"], await context.FeatureFlagOverrides.Select(f => f.Key).ToListAsync());

        // On the new state, the rule refuses A.
        var again = await WithServiceAsync(host, a => a.SetAsync("Search:Suggestions", "false", null, Reason, false, CancellationToken.None));
        Assert.Equal(FlagChangeStatus.Refused, again.Status);
    }

    // FF15, FF16, FF27, FF34
    [Fact]
    public async Task Rows_written_directly_go_into_the_configuration_only_when_valid()
    {
        using var host = await FlagsHostAsync();
        await InsertAsync(host, Row("Checkout:NewFlow", value: "TRUE"));
        await InsertAsync(host, Row("ConnectionStrings:Default", value: "true"));
        await InsertAsync(host, Row("Search:Suggestions", type: "integer", value: "5"));
        await InsertAsync(host, Row("Logging:LogLevel:Default", kind: "dynamic", type: "string", value: "Trace", schema: "{}"));

        Assert.True(await host.Get<FlagsPoller>().RefreshAsync(CancellationToken.None));

        var configuration = host.Get<IConfiguration>();
        Assert.Equal("false", configuration["Checkout:NewFlow"]);
        Assert.Null(configuration["ConnectionStrings:Default"]);
        Assert.Null(configuration["Logging:LogLevel:Default"]);
        Assert.Equal(4, host.Get<FlagsPoller>().Last!.Ignored.Count);
    }

    // FF13
    [Fact]
    public async Task Before_the_migration_the_table_counts_as_empty_and_after_it_the_rows_apply()
    {
        using var host = await FlagsHostAsync(migrate: false);
        var poller = host.Get<FlagsPoller>();

        Assert.True(await poller.RefreshAsync(CancellationToken.None));
        Assert.Equal("false", host.Get<IConfiguration>()["Checkout:NewFlow"]);

        await host.Get<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None);
        await InsertAsync(host, Row("Checkout:NewFlow", value: "true"));
        Assert.True(await poller.RefreshAsync(CancellationToken.None));

        Assert.Equal("true", host.Get<IConfiguration>()["Checkout:NewFlow"]);
    }

    // FF3, FF23: a worker on the same database applies a change of the web host at its next poll.
    [Fact]
    public async Task A_worker_applies_a_change_of_the_web_host_at_its_next_poll()
    {
        using var web = await FlagsHostAsync();
        var time = new FakeTimeProvider();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Checkout:NewFlow"] = "false" });
        builder.Services.AddOptions<CheckoutOptions>().BindConfiguration("Checkout");
        builder.Services.AddAdminKitFeatureFlagReader(builder.Configuration, o => database.Use(o, web.ConnectionString), Declare);
        using var worker = builder.Build();
        var poller = worker.Services.GetRequiredService<FlagsPoller>();
        poller.FirstPollOffset = () => TimeSpan.FromSeconds(30);
        await poller.StartingAsync(CancellationToken.None);
        var monitor = worker.Services.GetRequiredService<IOptionsMonitor<CheckoutOptions>>();
        var live = worker.Services.GetRequiredService<IOptions<CheckoutOptions>>();

        Assert.Equal(FlagChangeStatus.Saved, (await WithServiceAsync(web, s => s.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None))).Status);
        Assert.False(monitor.CurrentValue.NewFlow);

        time.Advance(TimeSpan.FromSeconds(30));
        for (var i = 0; i < 300 && !monitor.CurrentValue.NewFlow; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(monitor.CurrentValue.NewFlow);
        Assert.True(live.Value.NewFlow);
        Assert.Null(worker.Services.GetService<IAdminAuthorization>());
        await poller.StoppingAsync(CancellationToken.None);
    }

    private static void Declare(AdminFeatureFlagsBuilder flags) => flags
        .AddFlag("Checkout:NewFlow")
        .AddFlag("Search:Suggestions")
        .Requires("Checkout:NewFlow", "Search:Suggestions")
        .AddLiveOptions<CheckoutOptions>("Checkout");

    private Task<DatabaseHost> FlagsHostAsync(
        Dictionary<string, string?>? lower = null,
        bool migrate = true,
        Action<IServiceCollection>? extra = null,
        Action<AdminFeatureFlagsBuilder>? declare = null) =>
        DatabaseHost.CreateAsync(database, migrate: migrate, extend: (builder, adminKit) =>
        {
            builder.Configuration.AddInMemoryCollection(lower ?? new Dictionary<string, string?>
            {
                ["Checkout:NewFlow"] = "false",
                ["Search:Suggestions"] = "true",
            });
            builder.Services.AddOptions<CheckoutOptions>().BindConfiguration("Checkout");
            adminKit.AddFeatureFlags(builder.Configuration, declare ?? Declare);

            // The suites have no signed-in admin; the permission checks are unit tests (ServiceTests).
            builder.Services.AddScoped<IAdminAuthorization, AllowAll>();
            extra?.Invoke(builder.Services);
        });

    private static async Task<T> WithDynamicAsync<T>(DatabaseHost host, Func<DynamicKeysService, Task<T>> work)
    {
        await using var scope = host.Host.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<DynamicKeysService>());
    }

    private static async Task<T> WithServiceAsync<T>(DatabaseHost host, Func<FlagsService, Task<T>> work)
    {
        await using var scope = host.Host.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<FlagsService>());
    }

    private static Task<int> InsertAsync(DatabaseHost host, AdminFeatureFlagOverride row) =>
        host.InUnitAsync((c, ct) =>
        {
            c.FeatureFlagOverrides.Add(row);
            return c.SaveChangesAsync(ct);
        });

    private static AdminFeatureFlagOverride Row(string key, string kind = "declared", string type = "bool", string value = "true", string? schema = null) => new()
    {
        Key = key,
        Kind = kind,
        ValueSchema = schema,
        ValueType = type,
        Value = value,
        Reason = Reason,
        UpdatedAt = DateTimeOffset.UtcNow,
        UpdatedBy = "system:test",
        Version = 1,
    };

    public sealed class CheckoutOptions
    {
        public bool NewFlow { get; set; }
    }

    private sealed class AllowAll : IAdminAuthorization
    {
        public Task<bool> HasPermissionAsync(string permission, CancellationToken ct = default) => Task.FromResult(true);

        public Task EnsurePermissionAsync(string permission, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FailingAuditLog : IAdminAuditLog
    {
        public Task WriteAsync(AdminAuditEntry entry, CancellationToken ct = default) => throw new InvalidOperationException("audit down");

        public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, CancellationToken ct) => throw new InvalidOperationException("audit down");

        public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, Func<T, AdminAuditResult> result, CancellationToken ct = default) =>
            throw new InvalidOperationException("audit down");
    }
}
