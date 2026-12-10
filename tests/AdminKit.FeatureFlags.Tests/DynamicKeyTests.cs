using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>Plan 3.4: the dynamic keys: create, set, edit the schema and delete, the isolation rules and the audit entries (FF31 to FF39).</summary>
public sealed class DynamicKeyTests
{
    private const string Reason = "Ticket 42";
    private const string Promo = "RemoteConfig:Promo:Text";

    private static readonly DynamicSchema PublicText = new(FlagValueType.String, new FlagLimits(MaxLength: 100), "Promo banner", true);

    private static (FlagParts Parts, MemoryFlagStore Store) Build(
        Action<AdminFeatureFlagsBuilder>? declare = null,
        IDictionary<string, string?>? lower = null,
        IAdminAuthorization? access = null,
        bool dynamic = true,
        params FlagRow[] rows)
    {
        var flags = new AdminFeatureFlagsBuilder();
        declare?.Invoke(flags);
        if (dynamic)
        {
            flags.AllowDynamicKeys(d => d.MaxKeys = 3);
        }

        var settings = flags.Build(readerMode: false);
        Assert.Empty(settings.Problems);
        var store = new MemoryFlagStore();
        foreach (var row in rows)
        {
            store.Add(row);
        }

        return (PageHarness.Parts(settings, flags, store, access ?? new TestAuthorization(FlagsPermissions.View, FlagsPermissions.Manage), lower, Validators), store);
    }

    private static void Validators(IServiceCollection services)
    {
        services.AddOptions<LimitedOptions>().ValidateDataAnnotations();
        services.AddOptions<RequiredOptions>().ValidateDataAnnotations();
    }

    private static FlagRow DynamicRow(string key, string value, string type = "string", int version = 1, string? schema = null) =>
        TestFlags.Row(key, value, type, "dynamic", version, schema ?? new DynamicSchema(FlagValues.FromStoredName(type)!.Value, FlagLimits.None, null, false).ToJson());

    // FF31
    [Fact]
    public async Task A_public_key_is_made_applied_to_the_configuration_given_by_the_endpoint_and_audited()
    {
        var (parts, store) = Build();

        var result = await parts.Dynamic.CreateAsync("Promo:Text", PublicText, "Hello", Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Saved, result.Status);
        Assert.Equal("Hello", parts.Configuration.Configuration[Promo]);
        var write = Assert.Single(store.Writes);
        Assert.Equal(("flags.create", "feature_flag", Promo, Reason), (write.Audit.Action, write.Audit.TargetType, write.Audit.TargetId, write.Audit.Reason));
        Assert.Null(write.Audit.Before);
        Assert.Equal("dynamic", write.Kind);
        Assert.Equal("{\"type\":\"string\",\"maxLength\":100,\"description\":\"Promo banner\",\"public\":true}", write.Schema);
        var row = Assert.Single(store.Rows);
        Assert.Equal(("dynamic", "string", "Hello", 1), (row.Kind, row.ValueType, row.Value, row.Version));
        Assert.Equal(Promo, Assert.Single(parts.Poller.Last!.Dynamic).Key);
    }

    // FF31, FF9: the audit entry has the value, the schema and the source of the new key.
    [Fact]
    public async Task The_create_audit_has_the_value_the_schema_and_the_source()
    {
        var (parts, store) = Build();

        await parts.Dynamic.CreateAsync("Promo:Text", PublicText, "Hello", Reason, false, CancellationToken.None);

        var json = System.Text.Json.JsonSerializer.Serialize(store.Writes[0].Audit.After);
        Assert.Contains("\"value\":\"Hello\"", json, StringComparison.Ordinal);
        Assert.Contains("\"source\":\"Override\"", json, StringComparison.Ordinal);
        Assert.Contains("\"maxLength\":100", json, StringComparison.Ordinal);
        Assert.Contains("\"public\":true", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("integer", "42", "42")]
    [InlineData("number", "1.50", "1.5")]
    [InlineData("bool", "true", "true")]
    [InlineData("json", "{ \"a\": 1 }", "{\"a\":1}")]
    public async Task Every_value_type_can_be_made_with_the_canonical_text(string typeName, string input, string canonical)
    {
        var type = FlagValues.FromStoredName(typeName)!.Value;
        var (parts, store) = Build();

        var result = await parts.Dynamic.CreateAsync("Typed", new DynamicSchema(type, FlagLimits.None, null, false), input, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Saved, result.Status);
        Assert.Equal(canonical, store.Rows.Single().Value);
        Assert.Equal(typeName, store.Rows.Single().ValueType);
    }

    // FF32
    [Theory]
    [InlineData("RemoteConfig:Promo:Text")]
    [InlineData("RemoteConfig:Promo")]
    [InlineData("RemoteConfig:Promo:Text:Deep")]
    [InlineData("RemoteConfig")]
    public async Task A_key_that_the_configuration_already_uses_is_refused(string configured)
    {
        var (parts, store) = Build(lower: new Dictionary<string, string?> { [configured] = "x" });

        var result = await parts.Dynamic.CreateAsync("Promo:Text", PublicText, "Hello", Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, result.Status);
        Assert.Equal(["A configuration value already uses this key."], result.Messages);
        Assert.Empty(store.Writes);
    }

    // FF33
    [Theory]
    [InlineData("Promo", "Promo:Text", "RemoteConfig:Promo")]
    [InlineData("Promo:Text", "Promo", "RemoteConfig:Promo:Text")]
    public async Task A_key_cannot_be_a_value_and_a_section(string existing, string created, string other)
    {
        var (parts, store) = Build(rows: DynamicRow("RemoteConfig:" + existing, "x"));

        var result = await parts.Dynamic.CreateAsync(created, PublicText, "Hello", Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, result.Status);
        Assert.Equal([$"The key {other} is a parent or a child of this key. One key cannot be a value and a section."], result.Messages);
        Assert.Empty(store.Writes);
    }

    [Fact]
    public async Task A_name_that_exists_is_refused_without_regard_to_case()
    {
        var (parts, _) = Build(rows: DynamicRow(Promo, "x"));

        var result = await parts.Dynamic.CreateAsync("promo:text", PublicText, "Hello", Reason, false, CancellationToken.None);

        Assert.Equal(["A key with this name already exists."], result.Messages);
    }

    // FF36
    [Fact]
    public async Task The_quota_of_keys_and_of_bytes_refuses_a_create()
    {
        var (full, _) = Build(rows: [DynamicRow("RemoteConfig:A", "1"), DynamicRow("RemoteConfig:B", "2"), DynamicRow("RemoteConfig:C", "3")]);

        var result = await full.Dynamic.CreateAsync("D", PublicText, "4", Reason, false, CancellationToken.None);

        Assert.Equal((FlagChangeStatus.Invalid, "The limit of 3 keys is reached."), (result.Status, result.Messages[0]));

        var flags = new AdminFeatureFlagsBuilder().AllowDynamicKeys(d => d.MaxTotalBytes = 64 * 1024);
        var store = new MemoryFlagStore();
        store.Add(DynamicRow("RemoteConfig:Big", new string('x', 64 * 1024 - 5)));
        var parts = PageHarness.Parts(flags.Build(false), flags, store, new TestAuthorization(FlagsPermissions.Manage));

        var bytes = await parts.Dynamic.CreateAsync("More", new DynamicSchema(FlagValueType.String, FlagLimits.None, null, false), "123456", Reason, false, CancellationToken.None);

        Assert.Equal((FlagChangeStatus.Invalid, "The limit for the size of all values is reached."), (bytes.Status, bytes.Messages[0]));
        Assert.Empty(store.Writes);
    }

    [Theory]
    [InlineData("Ai:ApiKey")]
    [InlineData("Bad name")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_bad_name_is_refused_and_nothing_is_written(string? name)
    {
        var (parts, store) = Build();

        var result = await parts.Dynamic.CreateAsync(name, PublicText, "Hello", Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, result.Status);
        Assert.Empty(store.Writes);
    }

    [Fact]
    public async Task A_value_that_fails_the_schema_a_schema_that_is_not_valid_and_a_missing_reason_are_refused()
    {
        var (parts, store) = Build();
        var schema = new DynamicSchema(FlagValueType.Integer, new FlagLimits(0, 10), null, false);

        var tooBig = await parts.Dynamic.CreateAsync("Count", schema, "11", Reason, false, CancellationToken.None);
        var badSchema = await parts.Dynamic.CreateAsync("Count", schema with { Limits = new FlagLimits(10, 0) }, "5", Reason, false, CancellationToken.None);
        var noReason = await parts.Dynamic.CreateAsync("Count", schema, "5", "  ", false, CancellationToken.None);
        var longText = await parts.Dynamic.CreateAsync("Text", schema with { Type = FlagValueType.String, Description = new string('d', 501) }, "5", Reason, false, CancellationToken.None);

        Assert.Equal(["The value must be at most 10."], tooBig.Messages);
        Assert.Equal(["The minimum must not be more than the maximum."], badSchema.Messages);
        Assert.Equal("A reason of 1 to 1000 characters is required.", noReason.Messages[0]);
        Assert.Equal("The description is longer than 500 characters.", longText.Messages[0]);
        Assert.Empty(store.Writes);
    }

    // FF39
    [Fact]
    public async Task When_dynamic_keys_are_off_the_service_refuses_every_dynamic_operation()
    {
        var (parts, store) = Build(dynamic: false, rows: DynamicRow(Promo, "x"));

        var create = await parts.Dynamic.CreateAsync("Promo", PublicText, "x", Reason, false, CancellationToken.None);
        var schema = await parts.Dynamic.EditSchemaAsync(Promo, PublicText, 1, Reason, CancellationToken.None);
        var delete = await parts.Dynamic.DeleteAsync(Promo, 1, Reason, false, CancellationToken.None);
        var set = await parts.Flags.SetAsync(Promo, "y", 1, Reason, false, CancellationToken.None);
        var name = await parts.Dynamic.CheckNameAsync("Promo", [], CancellationToken.None);

        Assert.All(new[] { create, schema, delete }, r => Assert.Equal((FlagChangeStatus.Invalid, "Dynamic keys are not on."), (r.Status, r.Messages[0])));
        Assert.Equal(FlagChangeStatus.NotFound, set.Status);
        Assert.Equal("Dynamic keys are not on.", name);
        Assert.Empty(store.Writes);
    }

    [Fact]
    public async Task The_name_check_tells_the_problem_as_the_admin_types()
    {
        var (parts, _) = Build(lower: new Dictionary<string, string?> { ["RemoteConfig:Used"] = "x" }, rows: DynamicRow("RemoteConfig:Promo", "x"));
        string[] existing = ["RemoteConfig:Promo"];

        Assert.Null(await parts.Dynamic.CheckNameAsync("Fresh", existing, CancellationToken.None));
        Assert.Equal("A key with this name already exists.", await parts.Dynamic.CheckNameAsync("PROMO", existing, CancellationToken.None));
        Assert.StartsWith("The key RemoteConfig:Promo is a parent or a child", await parts.Dynamic.CheckNameAsync("Promo:Text", existing, CancellationToken.None), StringComparison.Ordinal);
        Assert.Equal("A configuration value already uses this key.", await parts.Dynamic.CheckNameAsync("Used", existing, CancellationToken.None));
        Assert.Contains("secret", (await parts.Dynamic.CheckNameAsync("Ai:ApiKey", existing, CancellationToken.None))!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_method_checks_the_permission_before_it_reads_anything()
    {
        var access = new TestAuthorization(FlagsPermissions.View);
        var (parts, store) = Build(access: access, rows: DynamicRow(Promo, "x"));

        await Assert.ThrowsAsync<AdminForbiddenException>(() => parts.Dynamic.CreateAsync("A", PublicText, "x", Reason, false, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => parts.Dynamic.EditSchemaAsync(Promo, PublicText, 1, Reason, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => parts.Dynamic.DeleteAsync(Promo, 1, Reason, false, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => parts.Dynamic.CheckNameAsync("A", [], CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => parts.Flags.SetAsync(Promo, "y", 1, Reason, false, CancellationToken.None));

        Assert.All(access.Checked, p => Assert.Equal(FlagsPermissions.Manage, p));
        Assert.Equal(5, access.Checked.Count);
        Assert.Empty(store.Writes);
    }

    [Fact]
    public async Task A_dynamic_key_is_set_as_a_declared_key_against_its_own_schema()
    {
        var schema = new DynamicSchema(FlagValueType.Integer, new FlagLimits(0, 10), null, false).ToJson();
        var (parts, store) = Build(rows: DynamicRow("RemoteConfig:Count", "5", "integer", schema: schema));

        var tooBig = await parts.Flags.SetAsync("RemoteConfig:Count", "11", 1, Reason, false, CancellationToken.None);
        var saved = await parts.Flags.SetAsync("remoteconfig:count", " 7 ", 1, Reason, false, CancellationToken.None);

        Assert.Equal((FlagChangeStatus.Invalid, "The value must be at most 10."), (tooBig.Status, tooBig.Messages[0]));
        Assert.Equal(FlagChangeStatus.Saved, saved.Status);
        var write = Assert.Single(store.Writes);
        Assert.Equal(("flags.set", "dynamic", schema), (write.Audit.Action, write.Kind, write.Schema));
        Assert.Equal("7", parts.Configuration.Configuration["RemoteConfig:Count"]);
        Assert.Equal(2, store.Rows.Single().Version);
    }

    [Fact]
    public async Task A_set_with_an_old_version_is_a_conflict_and_a_reset_of_a_dynamic_key_is_refused()
    {
        var (parts, store) = Build(rows: DynamicRow(Promo, "x", version: 3));

        var stale = await parts.Flags.SetAsync(Promo, "y", 2, Reason, false, CancellationToken.None);
        var reset = await parts.Flags.ResetAsync(Promo, 3, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Conflict, stale.Status);
        Assert.Equal(FlagChangeStatus.Invalid, reset.Status);
        Assert.Equal("A dynamic key has no lower value to go back to. Delete the key instead.", reset.Messages[0]);
        Assert.Empty(store.Writes);
    }

    // FF37
    [Fact]
    public async Task A_schema_change_that_the_current_value_does_not_pass_is_refused()
    {
        var schema = new DynamicSchema(FlagValueType.Integer, new FlagLimits(0, 100), null, false);
        var (parts, store) = Build(rows: DynamicRow("RemoteConfig:Count", "80", "integer", schema: schema.ToJson()));

        var refused = await parts.Dynamic.EditSchemaAsync("RemoteConfig:Count", schema with { Limits = new FlagLimits(0, 50) }, 1, Reason, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, refused.Status);
        Assert.Equal("The current value does not pass the new limits. The value must be at most 50.", refused.Messages[0]);
        Assert.Empty(store.Writes);
    }

    [Fact]
    public async Task A_schema_change_is_written_with_the_old_and_the_new_schema_and_does_not_change_the_type_or_the_value()
    {
        var schema = new DynamicSchema(FlagValueType.Integer, new FlagLimits(0, 100), null, false);
        var (parts, store) = Build(rows: DynamicRow("RemoteConfig:Count", "80", "integer", schema: schema.ToJson()));

        var type = await parts.Dynamic.EditSchemaAsync("RemoteConfig:Count", schema with { Type = FlagValueType.Number }, 1, Reason, CancellationToken.None);
        var saved = await parts.Dynamic.EditSchemaAsync("RemoteConfig:Count", schema with { Limits = new FlagLimits(0, 90), Description = "Page size", Public = true }, 1, Reason, CancellationToken.None);

        Assert.Equal("The type of a key cannot change. Delete the key and create it again.", type.Messages[0]);
        Assert.Equal(FlagChangeStatus.Saved, saved.Status);
        var write = Assert.Single(store.Writes);
        Assert.Equal("flags.schema", write.Audit.Action);
        var before = System.Text.Json.JsonSerializer.Serialize(write.Audit.Before);
        var after = System.Text.Json.JsonSerializer.Serialize(write.Audit.After);
        Assert.Contains("\"max\":\"100\"", before, StringComparison.Ordinal);
        Assert.Contains("\"max\":\"90\"", after, StringComparison.Ordinal);
        Assert.Contains("\"public\":true", after, StringComparison.Ordinal);
        Assert.Equal("{\"type\":\"integer\",\"min\":0,\"max\":90,\"description\":\"Page size\",\"public\":true}", write.Schema);
        Assert.Equal("80", store.Rows.Single().Value);
        Assert.Equal("80", parts.Configuration.Configuration["RemoteConfig:Count"]);
    }

    [Fact]
    public async Task A_schema_change_of_an_unknown_key_or_with_an_old_version_is_not_found_or_a_conflict()
    {
        var (parts, _) = Build(rows: DynamicRow(Promo, "x", version: 2));

        var missing = await parts.Dynamic.EditSchemaAsync("RemoteConfig:Nope", PublicText, 1, Reason, CancellationToken.None);
        var stale = await parts.Dynamic.EditSchemaAsync(Promo, PublicText, 1, Reason, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.NotFound, missing.Status);
        Assert.Equal(FlagChangeStatus.Conflict, stale.Status);
    }

    // FF38
    [Fact]
    public async Task A_delete_removes_the_row_and_the_key_leaves_the_configuration_with_the_last_value_and_schema_in_the_audit()
    {
        var (parts, store) = Build(rows: DynamicRow(Promo, "Hello", schema: PublicText.ToJson()));
        await parts.Poller.RefreshAsync(CancellationToken.None);
        Assert.Equal("Hello", parts.Configuration.Configuration[Promo]);

        var result = await parts.Dynamic.DeleteAsync(Promo, 1, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Saved, result.Status);
        Assert.Empty(store.Rows);
        Assert.Null(parts.Configuration.Configuration[Promo]);
        var write = Assert.Single(store.Writes);
        Assert.Equal(("flags.delete", Promo, Reason), (write.Audit.Action, write.Audit.TargetId, write.Audit.Reason));
        var before = System.Text.Json.JsonSerializer.Serialize(write.Audit.Before);
        Assert.Contains("\"value\":\"Hello\"", before, StringComparison.Ordinal);
        Assert.Contains("\"maxLength\":100", before, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_delete_of_an_unknown_key_or_with_an_old_version_is_not_found_or_a_conflict_and_an_ignored_row_can_be_deleted()
    {
        var (parts, store) = Build(
            lower: new Dictionary<string, string?> { ["RemoteConfig:Shadowed"] = "deploy" },
            rows: [DynamicRow(Promo, "x", version: 2), DynamicRow("RemoteConfig:Shadowed", "x")]);

        Assert.Equal(FlagChangeStatus.NotFound, (await parts.Dynamic.DeleteAsync("RemoteConfig:Nope", 1, Reason, false, CancellationToken.None)).Status);
        Assert.Equal(FlagChangeStatus.Conflict, (await parts.Dynamic.DeleteAsync(Promo, 1, Reason, false, CancellationToken.None)).Status);
        Assert.Equal(FlagChangeStatus.Saved, (await parts.Dynamic.DeleteAsync("RemoteConfig:Shadowed", 1, Reason, false, CancellationToken.None)).Status);
        Assert.Equal("deploy", parts.Configuration.Configuration["RemoteConfig:Shadowed"]);
        Assert.Equal("Ignored", System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(System.Text.Json.JsonSerializer.Serialize(store.Writes.Single().Audit.Before)).GetProperty("source").GetString());
    }

    // A rule sees a dynamic key through GetValue(fullKey) (plan 3.4).
    [Fact]
    public async Task A_rule_sees_the_dynamic_keys_after_the_change_and_refuses_it()
    {
        var (parts, store) = Build(f => f.AddRule<NoXRule>());

        var refused = await parts.Dynamic.CreateAsync("Banner", new DynamicSchema(FlagValueType.String, FlagLimits.None, null, false), "x", Reason, false, CancellationToken.None);
        var saved = await parts.Dynamic.CreateAsync("Banner", new DynamicSchema(FlagValueType.String, FlagLimits.None, null, false), "y", Reason, false, CancellationToken.None);

        Assert.Equal((FlagChangeStatus.Refused, "The banner cannot be x."), (refused.Status, refused.Messages[0]));
        Assert.Equal(FlagChangeStatus.Saved, saved.Status);
        Assert.Single(store.Writes);
    }

    [Fact]
    public async Task A_warning_of_a_rule_needs_the_confirmation_for_a_create_and_a_delete()
    {
        var (parts, store) = Build(f => f.AddRule<WarnAlwaysRule>(), rows: DynamicRow(Promo, "x"));
        var schema = new DynamicSchema(FlagValueType.String, FlagLimits.None, null, false);

        var needs = await parts.Dynamic.CreateAsync("Banner", schema, "y", Reason, false, CancellationToken.None);
        var confirmed = await parts.Dynamic.CreateAsync("Banner", schema, "y", Reason, true, CancellationToken.None);
        var deleteNeeds = await parts.Dynamic.DeleteAsync(Promo, 1, Reason, false, CancellationToken.None);
        var deleted = await parts.Dynamic.DeleteAsync(Promo, 1, Reason, true, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.NeedsConfirmation, needs.Status);
        Assert.Equal(FlagChangeStatus.Saved, confirmed.Status);
        Assert.Equal(FlagChangeStatus.NeedsConfirmation, deleteNeeds.Status);
        Assert.Equal(FlagChangeStatus.Saved, deleted.Status);
        Assert.Contains("\"Look twice.\"", System.Text.Json.JsonSerializer.Serialize(store.Writes[0].Audit.After), StringComparison.Ordinal);
    }

    // Plan 4.5: the options validation covers the dynamic keys under a live options section and the new value types.
    [Fact]
    public async Task Live_options_validation_applies_to_a_dynamic_key_under_the_section_and_to_a_typed_declared_key()
    {
        var (parts, store) = Build(
            f => f.AddInteger("Checkout:MaxItems").AddLiveOptions<LimitedOptions>("Checkout"),
            lower: new Dictionary<string, string?> { ["Checkout:MaxItems"] = "5" });

        var typed = await parts.Flags.SetAsync("Checkout:MaxItems", "80", null, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, typed.Status);
        Assert.Contains("MaxItems", typed.Messages[0], StringComparison.Ordinal);
        Assert.Empty(store.Writes);

        var (dynamic, dynamicStore) = Build(f => f.AddLiveOptions<LimitedOptions>("RemoteConfig:Checkout"));
        var schema = new DynamicSchema(FlagValueType.Integer, FlagLimits.None, null, false);

        var refused = await dynamic.Dynamic.CreateAsync("Checkout:MaxItems", schema, "80", Reason, false, CancellationToken.None);
        var saved = await dynamic.Dynamic.CreateAsync("Checkout:MaxItems", schema, "8", Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, refused.Status);
        Assert.Equal(FlagChangeStatus.Saved, saved.Status);
        Assert.Single(dynamicStore.Writes);
    }

    [Fact]
    public async Task A_delete_that_breaks_the_options_of_the_section_is_refused_and_the_old_value_does_not_show_through()
    {
        var (parts, store) = Build(
            f => f.AddLiveOptions<RequiredOptions>("RemoteConfig:Checkout"),
            rows: DynamicRow("RemoteConfig:Checkout:Name", "shop"));
        await parts.Poller.RefreshAsync(CancellationToken.None);

        var result = await parts.Dynamic.DeleteAsync("RemoteConfig:Checkout:Name", 1, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, result.Status);
        Assert.Contains("Name", result.Messages[0], StringComparison.Ordinal);
        Assert.Empty(store.Writes);
    }

    // Review #100
    [Fact]
    public async Task A_value_set_that_grows_the_total_over_the_quota_is_refused_and_a_smaller_one_is_not()
    {
        var flags = new AdminFeatureFlagsBuilder().AllowDynamicKeys(d => d.MaxTotalBytes = 64 * 1024);
        var store = new MemoryFlagStore();
        var schema = new DynamicSchema(FlagValueType.String, new FlagLimits(MaxLength: 16384), null, false).ToJson();
        foreach (var (name, size) in new[] { ("A", 10000), ("B", 16384), ("C", 16384), ("D", 16384), ("E", 5000) })
        {
            store.Add(TestFlags.Row("RemoteConfig:" + name, new string('x', size), "string", "dynamic", schema: schema));
        }

        var parts = PageHarness.Parts(flags.Build(false), flags, store, new TestAuthorization(FlagsPermissions.Manage));

        var grow = await parts.Flags.SetAsync("RemoteConfig:A", new string('y', 16384), 1, Reason, false, CancellationToken.None);
        var same = await parts.Flags.SetAsync("RemoteConfig:A", new string('y', 10000), 1, Reason, false, CancellationToken.None);

        Assert.Equal((FlagChangeStatus.Invalid, "The limit for the size of all values is reached."), (grow.Status, grow.Messages[0]));
        Assert.Equal(FlagChangeStatus.Saved, same.Status);
    }

    [Fact]
    public void Rows_that_differ_only_in_case_do_not_throw_and_none_of_them_applies()
    {
        var flags = new AdminFeatureFlagsBuilder().AllowDynamicKeys();
        var schema = new DynamicSchema(FlagValueType.String, FlagLimits.None, null, false).ToJson();

        var snapshot = FlagsSnapshot.Create(flags.Build(false),
        [
            TestFlags.Row("RemoteConfig:Promo", "1", "string", "dynamic", schema: schema),
            TestFlags.Row("RemoteConfig:PROMO", "2", "string", "dynamic", schema: schema),
            TestFlags.Row("RemoteConfig:Ok", "3", "string", "dynamic", schema: schema),
        ]);

        Assert.Equal(["RemoteConfig:Ok"], snapshot.Values.Keys);
        Assert.Equal(2, snapshot.DynamicRows.Count(r => r.Ignored == FlagIgnoreCause.Duplicate));
        Assert.Single(snapshot.Dynamic);
    }

    private sealed class NoXRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            if (context.GetValue("RemoteConfig:Banner") == "x")
            {
                context.Error("RemoteConfig:Banner", "The banner cannot be x.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class WarnAlwaysRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            if (context.Change is not null)
            {
                context.Warning(context.Change.Key, "Look twice.");
            }

            return ValueTask.CompletedTask;
        }
    }

    public sealed class LimitedOptions
    {
        [Range(0, 50)]
        public int MaxItems { get; set; }
    }

    public sealed class RequiredOptions
    {
        [Required]
        public string? Name { get; set; }
    }
}
