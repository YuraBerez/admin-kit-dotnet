using Microsoft.Extensions.Configuration;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>Plan 3.4 and 4.3: which dynamic rows go into the configuration (FF34, FF35) and which are ignored, with the cause.</summary>
public sealed class DynamicSnapshotTests
{
    private static readonly string TextSchema = new DynamicSchema(FlagValueType.String, new FlagLimits(MaxLength: 10), null, false).ToJson();

    private static FlagsSettings Settings(bool dynamic = true) =>
        TestFlags.Settings(f =>
        {
            f.AddFlag("Checkout:NewFlow");
            if (dynamic)
            {
                f.AllowDynamicKeys();
            }
        });

    private static FlagRow Dynamic(string key, string value, string type = "string", string? schema = null) =>
        TestFlags.Row(key, value, type, "dynamic", schema: schema ?? TextSchema);

    [Fact]
    public void A_valid_dynamic_row_under_the_prefix_goes_into_the_values_with_its_declaration()
    {
        var snapshot = FlagsSnapshot.Create(Settings(), [Dynamic("RemoteConfig:Promo:Text", "Hello")]);

        Assert.Equal("Hello", snapshot.Values["REMOTECONFIG:PROMO:TEXT"]);
        var row = Assert.Single(snapshot.DynamicRows);
        Assert.Null(row.Ignored);
        Assert.Equal(FlagValueType.String, row.Declaration!.Type);
        Assert.Equal(row, snapshot.Dynamic["RemoteConfig:Promo:Text"]);
        Assert.Empty(snapshot.Ignored);
    }

    // FF34
    [Fact]
    public void A_dynamic_row_outside_the_prefix_never_enters_the_configuration()
    {
        var snapshot = FlagsSnapshot.Create(Settings(), [Dynamic("Logging:LogLevel:Default", "Trace"), Dynamic("RemoteConfigX:Promo", "x")]);

        Assert.Empty(snapshot.Values);
        Assert.Empty(snapshot.DynamicRows);
        Assert.All(snapshot.Ignored.Values, i => Assert.Equal(FlagIgnoreCause.NotDeclared, i.Cause));
        Assert.Equal(2, snapshot.Ignored.Count);
    }

    [Fact]
    public void Dynamic_rows_are_ignored_when_dynamic_keys_are_off()
    {
        var snapshot = FlagsSnapshot.Create(Settings(dynamic: false), [Dynamic("RemoteConfig:Promo", "x")]);

        Assert.Empty(snapshot.Values);
        Assert.Equal(FlagIgnoreCause.DynamicKeysOff, snapshot.Ignored["RemoteConfig:Promo"].Cause);
    }

    // FF35
    [Fact]
    public void A_dynamic_row_that_the_configuration_now_shadows_is_ignored()
    {
        var shadowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "RemoteConfig:Promo:Text" };

        var snapshot = FlagsSnapshot.Create(Settings(), [Dynamic("RemoteConfig:Promo:Text", "Hello"), Dynamic("RemoteConfig:Other", "x")], shadowed.Contains);

        Assert.Equal(["RemoteConfig:Other"], snapshot.Values.Keys);
        var row = snapshot.DynamicRows.Single(r => r.Row.Key == "RemoteConfig:Promo:Text");
        Assert.Equal(FlagIgnoreCause.Shadows, row.Ignored);
        Assert.Equal(FlagIgnoreCause.Shadows, snapshot.Ignored["RemoteConfig:Promo:Text"].Cause);
        Assert.Single(snapshot.Dynamic);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"type\":\"date\"}")]
    [InlineData("{\"type\":\"string\",\"maxLength\":0}")]
    [InlineData(null)]
    public void A_row_with_a_stored_schema_that_is_not_valid_is_ignored_and_has_no_declaration(string? schema)
    {
        var snapshot = FlagsSnapshot.Create(Settings(), [TestFlags.Row("RemoteConfig:Promo", "x", "string", "dynamic", schema: schema)]);

        Assert.Empty(snapshot.Values);
        var row = Assert.Single(snapshot.DynamicRows);
        Assert.Equal((FlagIgnoreCause.ValueNotValid, null), (row.Ignored, row.Declaration));
    }

    [Fact]
    public void A_value_that_fails_its_own_schema_or_the_type_of_the_row_is_ignored()
    {
        var snapshot = FlagsSnapshot.Create(Settings(),
        [
            Dynamic("RemoteConfig:TooLong", "12345678901"),
            Dynamic("RemoteConfig:Other", "5", type: "integer"),
            Dynamic("RemoteConfig:Api:Key", "x"),
            Dynamic("RemoteConfig:Ai:ApiKey", "x"),
        ]);

        Assert.Equal(["RemoteConfig:Api:Key"], snapshot.Values.Keys);
        Assert.Equal(FlagIgnoreCause.ValueNotValid, snapshot.Ignored["RemoteConfig:TooLong"].Cause);
        Assert.Equal(FlagIgnoreCause.ValueNotValid, snapshot.Ignored["RemoteConfig:Other"].Cause);
        Assert.Equal(FlagIgnoreCause.ValueNotValid, snapshot.Ignored["RemoteConfig:Ai:ApiKey"].Cause);
    }

    [Fact]
    public void A_parent_row_that_has_a_child_row_is_ignored_and_the_child_applies()
    {
        var snapshot = FlagsSnapshot.Create(Settings(), [Dynamic("RemoteConfig:Promo", "x"), Dynamic("RemoteConfig:Promo:Text", "y"), Dynamic("RemoteConfig:Solo", "z")]);

        Assert.Equal(["RemoteConfig:Promo:Text", "RemoteConfig:Solo"], snapshot.Values.Keys.Order());
        Assert.Equal(FlagIgnoreCause.Conflicts, snapshot.Ignored["RemoteConfig:Promo"].Cause);
    }

    [Fact]
    public void Dynamic_rows_are_in_key_order_and_count_toward_the_bytes()
    {
        var snapshot = FlagsSnapshot.Create(Settings(), [Dynamic("RemoteConfig:B", "ДД"), Dynamic("RemoteConfig:A", "abc")]);

        Assert.Equal(["RemoteConfig:A", "RemoteConfig:B"], snapshot.DynamicRows.Select(r => r.Row.Key));
        Assert.Equal(7, snapshot.DynamicBytes);
    }

    [Fact]
    public void A_declared_row_with_the_kind_declared_is_not_a_dynamic_row()
    {
        var snapshot = FlagsSnapshot.Create(Settings(), [TestFlags.Row("Checkout:NewFlow", "true")]);

        Assert.Equal("true", snapshot.Values["Checkout:NewFlow"]);
        Assert.Empty(snapshot.DynamicRows);
    }

    [Fact]
    public async Task The_poller_applies_dynamic_rows_and_a_later_deploy_value_wins_without_a_row_change()
    {
        var settings = Settings();
        var reader = new FakeReader(Dynamic("RemoteConfig:Promo:Text", "Hello"));
        var (root, provider) = TestFlags.Configuration();
        var poller = TestFlags.Poller(settings, reader, provider, root, new Microsoft.Extensions.Time.Testing.FakeTimeProvider());

        Assert.True(await poller.RefreshAsync(CancellationToken.None));
        Assert.Equal("Hello", root["RemoteConfig:Promo:Text"]);

        // A deploy adds the same full key to a lower source: the next poll ignores the dynamic row.
        var (rootWithDeploy, providerWithDeploy) = TestFlags.Configuration(new Dictionary<string, string?> { ["RemoteConfig:Promo:Text"] = "From appsettings" });
        var again = TestFlags.Poller(settings, reader, providerWithDeploy, rootWithDeploy, new Microsoft.Extensions.Time.Testing.FakeTimeProvider());

        Assert.True(await again.RefreshAsync(CancellationToken.None));
        Assert.Equal("From appsettings", rootWithDeploy["RemoteConfig:Promo:Text"]);
        Assert.Equal(FlagIgnoreCause.Shadows, again.Last!.Ignored["RemoteConfig:Promo:Text"].Cause);
    }

    [Fact]
    public async Task The_poller_never_puts_a_row_outside_the_prefix_or_a_row_of_an_undeclared_key_into_the_configuration()
    {
        var reader = new FakeReader(Dynamic("Logging:LogLevel:Default", "Trace"), Dynamic("ConnectionStrings:Main", "x"));
        var (root, provider) = TestFlags.Configuration(new Dictionary<string, string?> { ["Logging:LogLevel:Default"] = "Information" });
        var poller = TestFlags.Poller(Settings(), reader, provider, root, new Microsoft.Extensions.Time.Testing.FakeTimeProvider());

        await poller.RefreshAsync(CancellationToken.None);

        Assert.Equal("Information", root["Logging:LogLevel:Default"]);
        Assert.Null(root["ConnectionStrings:Main"]);
        Assert.DoesNotContain(root.AsEnumerable(), p => p.Key.StartsWith("RemoteConfig", StringComparison.Ordinal));
    }

    [Fact]
    public void The_schema_is_stored_with_only_the_members_of_its_type_and_reads_back()
    {
        var schema = new DynamicSchema(FlagValueType.Number, new FlagLimits(-1.5m, 2.5m, MaxLength: 5, MaxBytes: 9), "  A rate ", true);

        Assert.Equal("{\"type\":\"number\",\"min\":-1.5,\"max\":2.5,\"description\":\"A rate\",\"public\":true}", schema.ToJson());
        Assert.True(DynamicSchema.TryParse(schema.ToJson(), out var back));
        Assert.Equal(schema.Normalized(), back);
        Assert.Equal("{\"type\":\"bool\",\"public\":false}", new DynamicSchema(FlagValueType.Bool, FlagLimits.None, null, false).ToJson());
    }
}
