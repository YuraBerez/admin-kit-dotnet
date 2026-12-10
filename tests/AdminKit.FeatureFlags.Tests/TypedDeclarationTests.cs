namespace AdminKit.FeatureFlags.Tests;

/// <summary>Plan 3.1 to 3.4: the typed declarations, the dynamic prefix and the start checks that belong to them.</summary>
public sealed class TypedDeclarationTests
{
    [Fact]
    public void Each_type_has_its_declaration_with_the_limits_and_the_canonical_default()
    {
        var settings = TestFlags.Settings(f => f
            .AddFlag("A:Flag", d => { d.Default = true; d.Public = true; })
            .AddString("A:Text", d => { d.Default = "hi"; d.MaxLength = 20; d.Pattern = "^[a-z]+$"; })
            .AddInteger("A:Count", d => { d.Default = 20; d.Min = 10; d.Max = 100; })
            .AddNumber("A:Rate", d => { d.Default = 0.250m; d.Min = 0m; d.Max = 0.5m; })
            .AddJson("A:Doc", d => { d.Default = "{\"a\":1}"; d.MaxBytes = 100; }));

        Assert.Empty(settings.Problems);
        Assert.Equal(
            [FlagValueType.Bool, FlagValueType.String, FlagValueType.Integer, FlagValueType.Number, FlagValueType.Json],
            settings.Declarations.Select(d => d.Type));
        Assert.Equal(["true", "hi", "20", "0.25", "{\"a\":1}"], settings.Declarations.Select(d => d.Default));
        Assert.Equal(new FlagLimits(10, 100), settings.Find("A:Count")!.Limits);
        Assert.NotNull(settings.Find("A:Text")!.Pattern);
        Assert.True(settings.Find("A:Flag")!.Public);
        Assert.False(settings.Find("A:Text")!.Public);
    }

    [Fact]
    public void Limits_and_defaults_that_do_not_fit_stop_the_start_with_one_message_for_each()
    {
        var settings = TestFlags.Settings(f => f
            .AddString("A:Text", d => d.MaxLength = 0)
            .AddString("A:Pattern", d => d.Pattern = "([")
            .AddString("A:Default", d => { d.MaxLength = 3; d.Default = "toolong"; })
            .AddInteger("A:Range", d => { d.Min = 10; d.Max = 5; })
            .AddInteger("A:Count", d => { d.Max = 5; d.Default = 6; })
            .AddNumber("A:Rate", d => { d.Min = 1m; d.Default = 0.5m; })
            .AddJson("A:Doc", d => { d.MaxBytes = 100000; d.Default = "{"; })
            .AddJson("A:Check", d => { d.Default = "[1]"; d.Validate = _ => "never"; }));

        Assert.Contains(settings.Problems, p => p.Contains("\"A:Text\": The maximum length must be 1 to 16384.", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"A:Pattern\": the pattern is not a valid regular expression.", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"A:Default\": the default is not valid. The text is longer than 3 characters.", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"A:Range\": The minimum must not be more than the maximum.", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"A:Count\": the default is not valid. The value must be at most 5.", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"A:Rate\": the default is not valid. The value must be at least 1.", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"A:Doc\": The maximum size must be 1 to 16384 bytes.", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"A:Check\": the default is not valid. never", StringComparison.Ordinal));
    }

    [Fact]
    public void Requires_needs_a_bool_flag_and_a_secret_like_key_of_any_type_is_refused()
    {
        var settings = TestFlags.Settings(f => f
            .AddInteger("A:Count")
            .AddFlag("A:Flag")
            .AddString("Ai:ApiKey")
            .Requires("A:Flag", "A:Count"));

        Assert.Contains(settings.Problems, p => p.Contains("\"A:Count\" is not a bool flag", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("looks like a secret", StringComparison.Ordinal));
    }

    [Fact]
    public void Dynamic_keys_are_off_by_default_and_have_a_default_prefix_and_quota_when_on()
    {
        Assert.Null(TestFlags.Settings(f => f.AddFlag("A:B")).Dynamic);

        var settings = TestFlags.Settings(f => f.AllowDynamicKeys());

        Assert.Empty(settings.Problems);
        Assert.Equal(new DynamicKeySettings("RemoteConfig", 200, 1024 * 1024), settings.Dynamic);
    }

    [Theory]
    [InlineData("", 200, 1048576)]
    [InlineData("Bad Prefix", 200, 1048576)]
    [InlineData("A:B:C:D", 200, 1048576)]
    [InlineData("Auth:ApiKey", 200, 1048576)]
    [InlineData("RemoteConfig", 0, 1048576)]
    [InlineData("RemoteConfig", 1001, 1048576)]
    [InlineData("RemoteConfig", 200, 65535)]
    [InlineData("RemoteConfig", 200, 4194305)]
    public void A_dynamic_prefix_or_quota_out_of_range_stops_the_start(string prefix, int maxKeys, int maxBytes)
    {
        var settings = TestFlags.Settings(f => f.AllowDynamicKeys(d => { d.Prefix = prefix; d.MaxKeys = maxKeys; d.MaxTotalBytes = maxBytes; }));

        Assert.Single(settings.Problems);
        Assert.StartsWith("AllowDynamicKeys:", settings.Problems[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RemoteConfig:Home")]
    [InlineData("RemoteConfig")]
    [InlineData("RemoteConfig:Home:Sections")]
    public void The_dynamic_prefix_is_never_a_declared_key_or_its_parent_or_child(string declared)
    {
        var settings = TestFlags.Settings(f => f.AddFlag(declared).AllowDynamicKeys());

        Assert.Contains(settings.Problems, p => p.Contains("must never shadow a declared key", StringComparison.Ordinal) && p.Contains(declared, StringComparison.Ordinal));
    }

    [Fact]
    public void A_declared_key_next_to_the_prefix_is_not_a_problem()
    {
        Assert.Empty(TestFlags.Settings(f => f.AddFlag("RemoteConfigX:Flag").AddFlag("Other:Flag").AllowDynamicKeys()).Problems);
    }

    [Theory]
    [InlineData("Promo", null)]
    [InlineData("Promo:Text", null)]
    [InlineData("a:b:c:d", null)]
    [InlineData("Ui:HotPaths", null)]
    [InlineData("", "Enter a name.")]
    [InlineData("a:b:c:d:e", "Use 1 to 4 parts of letters, digits and _ (each part starts with a letter), joined by ':'.")]
    [InlineData("1abc", "Use 1 to 4 parts of letters, digits and _ (each part starts with a letter), joined by ':'.")]
    [InlineData("Promo Text", "Use 1 to 4 parts of letters, digits and _ (each part starts with a letter), joined by ':'.")]
    [InlineData("Ai:ApiKey", "The name looks like a secret (\"apikey\"). Never store a secret as a key.")]
    [InlineData("Auth:Token", "The name looks like a secret (\"token\"). Never store a secret as a key.")]
    public void A_dynamic_name_follows_the_name_rules(string name, string? problem) =>
        Assert.Equal(problem, DynamicKeyNames.Problem(new DynamicKeySettings("RemoteConfig", 200, 1024 * 1024), name));

    [Fact]
    public void A_dynamic_name_is_at_most_100_characters_and_the_full_key_at_most_200()
    {
        var settings = new DynamicKeySettings(new string('p', 99), 200, 1024 * 1024);
        var longPrefix = new DynamicKeySettings(new string('p', 150), 200, 1024 * 1024);

        Assert.Null(DynamicKeyNames.Problem(settings, new string('a', 100)));
        Assert.Equal("The name is longer than 100 characters.", DynamicKeyNames.Problem(settings, new string('a', 101)));
        Assert.Equal("The key is longer than 200 characters.", DynamicKeyNames.Problem(longPrefix, new string('a', 60)));
    }

    // FF17
    [Fact]
    public void A_JSON_key_with_child_keys_in_the_configuration_stops_the_start()
    {
        var settings = TestFlags.Settings(f => f.AddJson("Home:Sections").AddJson("Home:Other"));
        var (root, provider) = TestFlags.Configuration(new Dictionary<string, string?>
        {
            ["Home:Sections:0:Title"] = "A",
            ["Home:Other"] = "[1]",
        });

        var problems = TestFlags.StartCheck(settings, root, provider).Problems();

        var problem = Assert.Single(problems);
        Assert.Contains("\"Home:Sections\" is a JSON key and the configuration has child keys under it. Write the default as one string value", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void The_configuration_helper_finds_the_shadow_of_a_dynamic_key_at_the_key_a_parent_or_a_child()
    {
        var (root, provider) = TestFlags.Configuration(new Dictionary<string, string?>
        {
            ["RemoteConfig:Same:Text"] = "x",
            ["RemoteConfig:Parent"] = "x",
            ["RemoteConfig:Child:Deep:Value"] = "x",
            ["RemoteConfig:Other:Text"] = "x",
        });
        var configuration = new FlagsConfiguration(root, provider);

        Assert.True(configuration.LowerShadows("RemoteConfig:Same:Text", "RemoteConfig"));
        Assert.True(configuration.LowerShadows("RemoteConfig:Parent:Text", "RemoteConfig"));
        Assert.True(configuration.LowerShadows("RemoteConfig:Child:Deep", "RemoteConfig"));
        Assert.True(configuration.LowerShadows("RemoteConfig:Child", "RemoteConfig"));
        Assert.False(configuration.LowerShadows("RemoteConfig:Fresh:Text", "RemoteConfig"));
        Assert.False(configuration.LowerShadows("RemoteConfig:Other:Different", "RemoteConfig"));
    }

    [Fact]
    public void A_value_at_the_prefix_itself_shadows_every_dynamic_key()
    {
        var (root, provider) = TestFlags.Configuration(new Dictionary<string, string?> { ["RemoteConfig"] = "x" });

        Assert.True(new FlagsConfiguration(root, provider).LowerShadows("RemoteConfig:Promo", "RemoteConfig"));
    }

    [Fact]
    public void A_value_of_the_flags_source_does_not_count_as_a_shadow()
    {
        var (root, provider) = TestFlags.Configuration();
        provider.Set(new Dictionary<string, string> { ["RemoteConfig:Promo"] = "x" });

        Assert.False(new FlagsConfiguration(root, provider).LowerShadows("RemoteConfig:Promo", "RemoteConfig"));
        Assert.Equal("x", root["RemoteConfig:Promo"]);
    }

    [Fact]
    public void The_start_check_still_passes_for_a_valid_typed_setup()
    {
        var settings = TestFlags.Settings(f => f.AddJson("Home:Sections").AddString("Banner:Text").AllowDynamicKeys());
        var (root, provider) = TestFlags.Configuration(new Dictionary<string, string?> { ["Home:Sections"] = "[1]" });

        Assert.Empty(TestFlags.StartCheck(settings, root, provider).Problems());
    }
}
