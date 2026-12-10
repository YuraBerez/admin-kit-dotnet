using AdminKit.Data;
using AdminKit.FeatureFlags;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.Database.Tests;

/// <summary>The value types and the dynamic keys on one provider (plan 3.2, 3.4 and 12): typed rows, the dynamic life cycle, the quota, the isolation rules and a second process.</summary>
public abstract partial class FeatureFlagSuite
{
    private const string Promo = "RemoteConfig:Promo:Text";

    private static readonly DynamicSchema PublicText = new(FlagValueType.String, new FlagLimits(MaxLength: 100), "Promo banner", true);

    private static void DeclareTyped(AdminFeatureFlagsBuilder flags) => flags
        .AddFlag("Checkout:NewFlow")
        .AddString("Banner:Text", d => d.MaxLength = 200)
        .AddInteger("Search:PageSize", d => { d.Min = 10; d.Max = 100; })
        .AddNumber("Pricing:Discount", d => { d.Min = 0m; d.Max = 0.5m; })
        .AddJson("Home:Sections", d => d.MaxBytes = 16 * 1024)
        .AllowDynamicKeys(d => d.MaxKeys = 3);

    private Task<DatabaseHost> TypedHostAsync(Dictionary<string, string?>? lower = null, Action<IServiceCollection>? extra = null) =>
        FlagsHostAsync(lower ?? new Dictionary<string, string?> { ["Search:PageSize"] = "20" }, extra: extra, declare: DeclareTyped);

    [Fact]
    public async Task Every_value_type_is_stored_in_its_canonical_text_and_applied_to_the_configuration()
    {
        using var host = await TypedHostAsync();
        var configuration = host.Get<IConfiguration>();
        var big = "[\"" + new string('x', 16 * 1024 - 4) + "\"]";

        foreach (var (key, input) in new[]
        {
            ("Banner:Text", "Hello Дб"),
            ("Search:PageSize", " 42 "),
            ("Pricing:Discount", "0.250"),
            ("Home:Sections", big),
        })
        {
            var result = await WithServiceAsync(host, s => s.SetAsync(key, input, null, Reason, false, CancellationToken.None));
            Assert.Equal(FlagChangeStatus.Saved, result.Status);
        }

        Assert.Equal("Hello Дб", configuration["Banner:Text"]);
        Assert.Equal("42", configuration["Search:PageSize"]);
        Assert.Equal("0.25", configuration["Pricing:Discount"]);
        Assert.Equal(big, configuration["Home:Sections"]);
        await using var context = await host.ContextAsync();
        var rows = await context.FeatureFlagOverrides.OrderBy(r => r.Key).ToListAsync();
        Assert.Equal(["string", "json", "number", "integer"], rows.Select(r => r.ValueType));
        Assert.Equal(big, rows.Single(r => r.Key == "Home:Sections").Value);
        Assert.Equal(16 * 1024, System.Text.Encoding.UTF8.GetByteCount(big));
    }

    [Fact]
    public async Task A_value_that_fails_its_type_or_limit_is_refused_and_a_row_with_such_a_value_is_ignored_by_the_poller()
    {
        using var host = await TypedHostAsync();

        var refused = await WithServiceAsync(host, s => s.SetAsync("Search:PageSize", "500", null, Reason, false, CancellationToken.None));
        await InsertAsync(host, Row("Search:PageSize", type: "integer", value: "500"));
        await InsertAsync(host, Row("Pricing:Discount", type: "number", value: "0.50"));
        await InsertAsync(host, Row("Banner:Text", type: "string", value: "ok"));

        Assert.Equal(FlagChangeStatus.Invalid, refused.Status);
        Assert.True(await host.Get<FlagsPoller>().RefreshAsync(CancellationToken.None));
        var configuration = host.Get<IConfiguration>();
        Assert.Equal("20", configuration["Search:PageSize"]);
        Assert.Null(configuration["Pricing:Discount"]);
        Assert.Equal("ok", configuration["Banner:Text"]);
        Assert.Equal(FlagIgnoreCause.ValueNotValid, host.Get<FlagsPoller>().Last!.Ignored["Search:PageSize"].Cause);
        Assert.Equal(FlagIgnoreCause.ValueNotValid, host.Get<FlagsPoller>().Last!.Ignored["Pricing:Discount"].Cause);
    }

    // FF31, FF37, FF38, FF9
    [Fact]
    public async Task A_dynamic_key_is_made_set_changed_and_deleted_with_one_audit_entry_each_in_the_same_unit()
    {
        using var host = await TypedHostAsync();
        var configuration = host.Get<IConfiguration>();

        var create = await WithDynamicAsync(host, d => d.CreateAsync("Promo:Text", PublicText, "Hello", Reason, false, CancellationToken.None));
        var set = await WithServiceAsync(host, s => s.SetAsync(Promo, "Hi", 1, Reason, false, CancellationToken.None));
        var schema = await WithDynamicAsync(host, d => d.EditSchemaAsync(Promo, PublicText with { Public = false, Description = "Changed" }, 2, Reason, CancellationToken.None));

        Assert.Equal([FlagChangeStatus.Saved, FlagChangeStatus.Saved, FlagChangeStatus.Saved], [create.Status, set.Status, schema.Status]);
        Assert.Equal("Hi", configuration[Promo]);
        await using (var context = await host.ContextAsync())
        {
            var row = await context.FeatureFlagOverrides.SingleAsync();
            Assert.Equal((Promo, "dynamic", "string", "Hi", 3), (row.Key, row.Kind, row.ValueType, row.Value, row.Version));
            // PostgreSQL jsonb and SQL Server keep their own JSON text form, so compare the schema, not the text.
            Assert.True(DynamicSchema.TryParse(row.ValueSchema, out var stored));
            Assert.Equal((PublicText with { Public = false, Description = "Changed" }).Normalized(), stored);
        }

        var delete = await WithDynamicAsync(host, d => d.DeleteAsync(Promo, 3, Reason, false, CancellationToken.None));

        Assert.Equal(FlagChangeStatus.Saved, delete.Status);
        Assert.Null(configuration[Promo]);
        await using var after = await host.ContextAsync();
        Assert.Empty(await after.FeatureFlagOverrides.ToListAsync());
        var entries = await after.AuditEntries.Where(e => e.TargetType == "feature_flag").OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(["flags.create", "flags.set", "flags.schema", "flags.delete"], entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal((Promo, Reason), (e.TargetId, e.Reason)));
        Assert.Contains("\"Hi\"", entries[3].Before, StringComparison.Ordinal);
        Assert.Contains("\"Changed\"", entries[3].Before, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_audit_failure_rolls_a_dynamic_create_back()
    {
        using var host = await TypedHostAsync(extra: s => s.AddScoped<IAdminAuditLog, FailingAuditLog>());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            WithDynamicAsync(host, d => d.CreateAsync("Promo:Text", PublicText, "Hello", Reason, false, CancellationToken.None)));

        await using var context = await host.ContextAsync();
        Assert.Empty(await context.FeatureFlagOverrides.ToListAsync());
    }

    // FF36
    [Fact]
    public async Task The_quota_of_keys_is_enforced_on_the_database_rows()
    {
        using var host = await TypedHostAsync();
        foreach (var name in new[] { "A", "B", "C" })
        {
            var made = await WithDynamicAsync(host, d => d.CreateAsync(name, PublicText, "v", Reason, false, CancellationToken.None));
            Assert.Equal(FlagChangeStatus.Saved, made.Status);
        }

        var refused = await WithDynamicAsync(host, d => d.CreateAsync("D", PublicText, "v", Reason, false, CancellationToken.None));
        var list = await WithServiceAsync(host, s => s.ListAsync(CancellationToken.None));

        Assert.Equal((FlagChangeStatus.Invalid, "The limit of 3 keys is reached."), (refused.Status, refused.Messages[0]));
        Assert.True(list.Dynamic!.QuotaReached);
        Assert.Equal(3, list.Dynamic.Rows.Count);
        Assert.Equal(3, list.Dynamic.Bytes);
    }

    // FF32, FF33
    [Fact]
    public async Task A_dynamic_key_never_shadows_the_configuration_or_another_dynamic_key()
    {
        using var host = await TypedHostAsync(new Dictionary<string, string?> { ["RemoteConfig:Used:Text"] = "deploy" });

        var shadow = await WithDynamicAsync(host, d => d.CreateAsync("Used:Text", PublicText, "v", Reason, false, CancellationToken.None));
        var made = await WithDynamicAsync(host, d => d.CreateAsync("Promo", PublicText, "v", Reason, false, CancellationToken.None));
        var child = await WithDynamicAsync(host, d => d.CreateAsync("Promo:Text", PublicText, "v", Reason, false, CancellationToken.None));

        Assert.Equal("A configuration value already uses this key.", shadow.Messages[0]);
        Assert.Equal(FlagChangeStatus.Saved, made.Status);
        Assert.Contains("One key cannot be a value and a section.", child.Messages[0], StringComparison.Ordinal);
    }

    // FF34, FF35
    [Fact]
    public async Task Dynamic_rows_written_directly_apply_only_under_the_prefix_and_never_over_the_configuration()
    {
        using var host = await TypedHostAsync(new Dictionary<string, string?> { ["RemoteConfig:Shadow"] = "deploy", ["Logging:LogLevel:Default"] = "Information" });
        var schema = PublicText.ToJson();
        await InsertAsync(host, Row("Logging:LogLevel:Default", kind: "dynamic", value: "Trace", type: "string", schema: schema));
        await InsertAsync(host, Row("RemoteConfig:Shadow", kind: "dynamic", value: "dynamic", type: "string", schema: schema));
        await InsertAsync(host, Row("RemoteConfig:Fine", kind: "dynamic", value: "applies", type: "string", schema: schema));

        Assert.True(await host.Get<FlagsPoller>().RefreshAsync(CancellationToken.None));

        var configuration = host.Get<IConfiguration>();
        Assert.Equal("Information", configuration["Logging:LogLevel:Default"]);
        Assert.Equal("deploy", configuration["RemoteConfig:Shadow"]);
        Assert.Equal("applies", configuration["RemoteConfig:Fine"]);
        var ignored = host.Get<FlagsPoller>().Last!.Ignored;
        Assert.Equal(FlagIgnoreCause.NotDeclared, ignored["Logging:LogLevel:Default"].Cause);
        Assert.Equal(FlagIgnoreCause.Shadows, ignored["RemoteConfig:Shadow"].Cause);
    }

    // The write skew check also covers a create: a change of another row between the read and the write gives Conflict.
    [Fact]
    public async Task A_create_loses_when_another_row_changes_between_the_checks_and_the_write()
    {
        using var host = await TypedHostAsync();
        await using var scope = host.Host.Services.CreateAsyncScope();
        var dynamic = scope.ServiceProvider.GetRequiredService<DynamicKeysService>();
        dynamic.BeforeWrite = async _ =>
        {
            var other = await WithDynamicAsync(host, d => d.CreateAsync("Other", PublicText, "v", Reason, false, CancellationToken.None));
            Assert.Equal(FlagChangeStatus.Saved, other.Status);
        };

        var result = await dynamic.CreateAsync("Promo:Text", PublicText, "Hello", Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Conflict, result.Status);
        await using var context = await host.ContextAsync();
        Assert.Equal(["RemoteConfig:Other"], await context.FeatureFlagOverrides.Select(r => r.Key).ToListAsync());
    }

    // FF3 with a dynamic key: a worker with the same declarations applies a dynamic key at its next poll.
    [Fact]
    public async Task A_worker_applies_a_dynamic_key_of_the_web_host_at_its_next_poll()
    {
        using var web = await TypedHostAsync();
        var time = new FakeTimeProvider();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Search:PageSize"] = "20" });
        builder.Services.AddAdminKitFeatureFlagReader(builder.Configuration, o => database.Use(o, web.ConnectionString), DeclareTyped);
        using var worker = builder.Build();
        var poller = worker.Services.GetRequiredService<FlagsPoller>();
        poller.FirstPollOffset = () => TimeSpan.FromSeconds(30);
        await poller.StartingAsync(CancellationToken.None);
        var configuration = worker.Services.GetRequiredService<IConfiguration>();

        Assert.Equal(FlagChangeStatus.Saved, (await WithDynamicAsync(web, d => d.CreateAsync("Promo:Text", PublicText, "Hello", Reason, false, CancellationToken.None))).Status);
        Assert.Null(configuration[Promo]);

        time.Advance(TimeSpan.FromSeconds(30));
        for (var i = 0; i < 300 && configuration[Promo] is null; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal("Hello", configuration[Promo]);
        await poller.StoppingAsync(CancellationToken.None);
    }

    // Review #100: keys that differ only in case collide in IConfiguration but not in the key column.
    [Fact]
    public async Task Two_dynamic_rows_that_differ_only_in_case_are_ignored_and_each_can_be_deleted()
    {
        using var host = await TypedHostAsync();
        var schema = PublicText.ToJson();
        await InsertAsync(host, Row("RemoteConfig:Promo", kind: "dynamic", value: "one", type: "string", schema: schema));
        await InsertAsync(host, Row("RemoteConfig:promo", kind: "dynamic", value: "two", type: "string", schema: schema));
        await InsertAsync(host, Row("RemoteConfig:Fine", kind: "dynamic", value: "applies", type: "string", schema: schema));
        var poller = host.Get<FlagsPoller>();

        await poller.StartingAsync(CancellationToken.None);
        Assert.True(await poller.RefreshAsync(CancellationToken.None));

        var configuration = host.Get<IConfiguration>();
        Assert.Equal("applies", configuration["RemoteConfig:Fine"]);
        Assert.Null(configuration["RemoteConfig:Promo"]);
        Assert.Equal(FlagIgnoreCause.Duplicate, poller.Last!.Ignored["RemoteConfig:Promo"].Cause);
        Assert.Equal(FlagIgnoreCause.Duplicate, poller.Last.Ignored["RemoteConfig:promo"].Cause);
        var list = await WithServiceAsync(host, s => s.ListAsync(CancellationToken.None));
        Assert.Equal(
            [("RemoteConfig:Fine", null), ("RemoteConfig:Promo", FlagIgnoreCause.Duplicate), ("RemoteConfig:promo", FlagIgnoreCause.Duplicate)],
            list.Dynamic!.Rows.Select(r => (r.Row.Key, r.Ignored)));

        Assert.Equal(FlagChangeStatus.Saved, (await WithDynamicAsync(host, d => d.DeleteAsync("RemoteConfig:promo", 1, Reason, false, CancellationToken.None))).Status);
        Assert.Equal(FlagChangeStatus.Saved, (await WithServiceAsync(host, s => s.SetAsync("RemoteConfig:Fine", "changed", 1, Reason, false, CancellationToken.None))).Status);
        await poller.RefreshAsync(CancellationToken.None);
        Assert.Equal("one", configuration["RemoteConfig:Promo"]);
        Assert.Equal(FlagChangeStatus.Saved, (await WithDynamicAsync(host, d => d.CreateAsync("Other", PublicText, "v", Reason, false, CancellationToken.None))).Status);
        await poller.StoppingAsync(CancellationToken.None);
    }

    // Review #100: a value set must not grow the total over MaxTotalBytes.
    [Fact]
    public async Task A_value_set_cannot_grow_the_dynamic_values_over_the_total_size_quota()
    {
        using var host = await FlagsHostAsync(declare: f => f.AllowDynamicKeys(d => { d.MaxTotalBytes = 64 * 1024; d.MaxKeys = 10; }));
        var schema = new DynamicSchema(FlagValueType.String, new FlagLimits(MaxLength: 16384), null, false);
        foreach (var (name, size) in new[] { ("A", 10000), ("B", 16384), ("C", 16384), ("D", 16384), ("E", 5000) })
        {
            Assert.Equal(FlagChangeStatus.Saved, (await WithDynamicAsync(host, d => d.CreateAsync(name, schema, new string('x', size), Reason, false, CancellationToken.None))).Status);
        }

        var grow = await WithServiceAsync(host, s => s.SetAsync("RemoteConfig:A", new string('y', 16384), 1, Reason, false, CancellationToken.None));
        var shrink = await WithServiceAsync(host, s => s.SetAsync("RemoteConfig:A", "small", 1, Reason, false, CancellationToken.None));

        Assert.Equal((FlagChangeStatus.Invalid, "The limit for the size of all values is reached."), (grow.Status, grow.Messages[0]));
        Assert.Equal(FlagChangeStatus.Saved, shrink.Status);
    }
}
