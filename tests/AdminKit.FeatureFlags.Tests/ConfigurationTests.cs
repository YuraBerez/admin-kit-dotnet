using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>Plan 4.1 to 4.3: the provider, the snapshot filter, the configuration view and the start check.</summary>
public sealed class ConfigurationTests
{
    private static readonly FlagsSettings Settings = TestFlags.Settings(f => f
        .AddFlag("Checkout:NewFlow")
        .AddFlag("Search:Suggestions", d => d.Default = true));

    // FF25
    [Fact]
    public void The_same_data_raises_no_reload_and_a_change_raises_one()
    {
        var (root, provider) = TestFlags.Configuration();
        var reloads = 0;
        using var _ = Microsoft.Extensions.Primitives.ChangeToken.OnChange(root.GetReloadToken, () => reloads++);

        Assert.True(provider.Set(new Dictionary<string, string> { ["Checkout:NewFlow"] = "true" }));
        Assert.False(provider.Set(new Dictionary<string, string> { ["checkout:newflow"] = "true" }));
        Assert.True(provider.Set(new Dictionary<string, string>()));

        Assert.Equal(2, reloads);
        Assert.Null(root["Checkout:NewFlow"]);
    }

    // FF15, FF16, FF27
    [Fact]
    public void Snapshot_uses_only_valid_rows_of_declared_keys()
    {
        var snapshot = FlagsSnapshot.Create(Settings,
        [
            TestFlags.Row("checkout:newflow", "true"),
            TestFlags.Row("Search:Suggestions", "yes"),
            TestFlags.Row("ConnectionStrings:Default", "true"),
            TestFlags.Row("Logging:LogLevel:Default", "true", kind: "dynamic"),
        ]);

        Assert.Equal(new Dictionary<string, string> { ["Checkout:NewFlow"] = "true" }, snapshot.Values);
        Assert.Equal(FlagIgnoreCause.ValueNotValid, snapshot.Ignored["Search:Suggestions"].Cause);
        Assert.Equal(FlagIgnoreCause.NotDeclared, snapshot.Ignored["ConnectionStrings:Default"].Cause);
        Assert.Equal(FlagIgnoreCause.DynamicKeysOff, snapshot.Ignored["Logging:LogLevel:Default"].Cause);
    }

    [Fact]
    public void Snapshot_ignores_a_row_of_another_type()
    {
        var snapshot = FlagsSnapshot.Create(Settings, [TestFlags.Row("Checkout:NewFlow", "5", type: "integer")]);

        Assert.Empty(snapshot.Values);
        Assert.Equal(FlagIgnoreCause.TypeChanged, snapshot.Ignored["Checkout:NewFlow"].Cause);
    }

    [Fact]
    public void Lower_reads_the_sources_below_the_flags_source_only()
    {
        var (root, provider) = TestFlags.Configuration(
            lower: new Dictionary<string, string?> { ["Checkout:NewFlow"] = "false" },
            later: new Dictionary<string, string?> { ["Search:Suggestions"] = "false" });
        provider.Set(new Dictionary<string, string> { ["Checkout:NewFlow"] = "true" });
        var view = new FlagsConfiguration(root, provider);

        Assert.True(view.HasSource);
        Assert.Equal("false", view.Lower("Checkout:NewFlow"));
        Assert.Null(view.Lower("Search:Suggestions"));
        Assert.Single(view.LaterSetters("Search:Suggestions"));
        Assert.Empty(view.LaterSetters("Checkout:NewFlow"));
    }

    [Fact]
    public void State_gives_the_value_and_the_source_in_order()
    {
        var state = new FlagsState(Settings, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Checkout:NewFlow"] = "true" },
            k => k == "Search:Suggestions" ? null : "false");

        Assert.Equal(("true", FlagSource.Override), (state.Effective("Checkout:NewFlow"), state.SourceOf("Checkout:NewFlow")));
        Assert.Equal(("true", FlagSource.CodeDefault), (state.Effective("Search:Suggestions"), state.SourceOf("Search:Suggestions")));
        var reset = state.With("Checkout:NewFlow", null);
        Assert.Equal(("false", FlagSource.Configuration), (reset.Effective("Checkout:NewFlow"), reset.SourceOf("Checkout:NewFlow")));
        Assert.Null(reset.Effective("Not:Declared"));

        // The code default is not a configuration value (Q14).
        Assert.Null(reset.ConfigurationValues()["Search:Suggestions"]);
    }

    // FF19, FF30
    [Fact]
    public void A_later_source_that_sets_a_declared_key_fails_the_start_or_warns()
    {
        var later = new Dictionary<string, string?> { ["Checkout:NewFlow"] = "true" };
        var (root, provider) = TestFlags.Configuration(later: later);

        var failure = Assert.Throws<OptionsValidationException>(() => TestFlags.StartCheck(Settings, root, provider).ThrowIfInvalid());
        var warn = TestFlags.Settings(f => { f.LaterSources = AdminFeatureFlagLaterSources.Warn; f.AddFlag("Checkout:NewFlow"); });

        Assert.Contains(failure.Failures, f => f.Contains("sets \"Checkout:NewFlow\"", StringComparison.Ordinal));
        Assert.Empty(TestFlags.StartCheck(warn, root, provider).Problems());
    }

    [Fact]
    public void A_missing_source_and_a_reader_without_database_fail_the_start()
    {
        var other = new ConfigurationBuilder().Build();
        var reader = TestFlags.Settings(f => f.AddFlag("Checkout:NewFlow"), readerMode: true);

        var problems = TestFlags.StartCheck(reader, other, new FlagsConfigurationProvider()).Problems();

        Assert.Contains(problems, p => p.Contains("source is not in the configuration", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("no database is set", StringComparison.Ordinal));
        Assert.All(problems, p => Assert.StartsWith("AdminKit feature flags: ", p, StringComparison.Ordinal));
    }
}
