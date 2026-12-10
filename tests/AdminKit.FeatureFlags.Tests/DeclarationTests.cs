namespace AdminKit.FeatureFlags.Tests;

/// <summary>Plan 3.1 and 3.3: key syntax, the secret word check and the start problems of the declarations.</summary>
public sealed class DeclarationTests
{
    [Theory]
    [InlineData("Checkout")]
    [InlineData("Checkout:NewFlow")]
    [InlineData("a:b:c:d:e:f:g:h")]
    [InlineData("Search_v2:Page2")]
    public void Valid_keys_pass(string key) => Assert.True(FlagKeys.IsValidKey(key));

    [Theory]
    [InlineData("")]
    [InlineData("1Checkout")]
    [InlineData("Checkout:")]
    [InlineData(":Checkout")]
    [InlineData("Checkout::NewFlow")]
    [InlineData("Check-out")]
    [InlineData("Check out")]
    [InlineData("a:b:c:d:e:f:g:h:i")]
    [InlineData("Checkout:_x")]
    public void Invalid_keys_fail(string key) => Assert.False(FlagKeys.IsValidKey(key));

    [Fact]
    public void A_key_longer_than_200_characters_fails() => Assert.False(FlagKeys.IsValidKey(new string('a', 201)));

    // FF29: whole words only.
    [Theory]
    [InlineData("Ui:HotPaths")]
    [InlineData("Map:Footprint")]
    [InlineData("Account:Recovery")]
    [InlineData("Ai:MaxTokens")]
    [InlineData("Search:PageSize")]
    [InlineData("Keys:Enabled")]
    [InlineData("Passport:Check")]
    public void Keys_with_a_secret_substring_but_no_secret_word_pass(string key) => Assert.Null(FlagKeys.SecretWord(key));

    [Theory]
    [InlineData("Ai:ApiKey", "apikey")]
    [InlineData("Ai:Api_Key", "apikey")]
    [InlineData("Ai:APIKey", "apikey")]
    [InlineData("Auth:ClientSecret", "clientsecret")]
    [InlineData("Auth:AccessToken", "accesstoken")]
    [InlineData("Auth:Token", "token")]
    [InlineData("Db:DbPassword", "password")]
    [InlineData("ConnectionStrings:Main", "connectionstrings")]
    [InlineData("Billing:Secret2", "secret")]
    public void Secret_like_keys_are_found(string key, string word) => Assert.Equal(word, FlagKeys.SecretWord(key));

    [Fact]
    public void Words_split_at_case_underscores_and_digits() =>
        Assert.Equal(["max", "api", "key", "v"], FlagKeys.Words("MaxAPIKey2_v"));

    [Fact]
    public void Every_problem_of_the_declarations_is_reported()
    {
        var settings = TestFlags.Settings(f =>
        {
            f.ReloadInterval = TimeSpan.FromSeconds(1);
            f.AddFlag("Checkout:NewFlow")
                .AddFlag("checkout:newflow")
                .AddFlag("Bad Key")
                .AddFlag("Ai:ApiKey")
                .Requires("Checkout:NewFlow", "Missing:Flag")
                .AddLiveOptions<TestOptions>("bad path");
        });

        Assert.Contains(settings.Problems, p => p.Contains("declared twice", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"Bad Key\" is not a valid key", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("looks like a secret (\"apikey\")", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("\"Missing:Flag\" is not a declared key", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("ReloadInterval", StringComparison.Ordinal));
        Assert.Contains(settings.Problems, p => p.Contains("AddLiveOptions<TestOptions>", StringComparison.Ordinal));
        Assert.Equal(["Checkout:NewFlow"], settings.Declarations.Select(d => d.Key));
    }

    [Fact]
    public void More_than_500_keys_is_a_problem()
    {
        var settings = TestFlags.Settings(f =>
        {
            for (var i = 0; i <= FlagsSettings.MaxKeys; i++)
            {
                f.AddFlag($"F:K{i}");
            }
        });

        Assert.Contains(settings.Problems, p => p.Contains("the limit is 500", StringComparison.Ordinal));
    }

    [Fact]
    public void Find_is_case_insensitive_and_gives_the_canonical_key()
    {
        var settings = TestFlags.Settings(f => f.AddFlag("Checkout:NewFlow", d => d.Default = true));

        Assert.Equal("Checkout:NewFlow", settings.Find("CHECKOUT:newflow")!.Key);
        Assert.Equal("true", settings.Find("Checkout:NewFlow")!.Default);
        Assert.Empty(settings.Problems);
    }

    [Theory]
    [InlineData("true", "true")]
    [InlineData(" False ", "false")]
    [InlineData("TRUE", "true")]
    public void Bool_input_becomes_canonical(string input, string canonical)
    {
        var declaration = new FlagDeclaration("A", FlagValueType.Bool, null, null, null);

        Assert.True(FlagValues.TryParse(declaration, input, out var value, out _));
        Assert.Equal(canonical, value);
    }

    [Theory]
    [InlineData("bool", "true", true)]
    [InlineData("bool", "TRUE", false)]
    [InlineData("bool", "yes", false)]
    [InlineData("string", "true", false)]
    public void Stored_values_must_be_canonical_and_of_the_declared_type(string type, string value, bool valid) =>
        Assert.Equal(valid, FlagValues.IsValidStored(new FlagDeclaration("A", FlagValueType.Bool, null, null, null), type, value));

    [Theory]
    [InlineData("Checkout", "Checkout", true)]
    [InlineData("Checkout:NewFlow", "Checkout", true)]
    [InlineData("Checkout", "Checkout:Limits", true)]
    [InlineData("CheckoutV2:NewFlow", "Checkout", false)]
    [InlineData("Search:Suggestions", "Checkout", false)]
    public void Live_options_cover_the_same_path_a_parent_or_a_child(string key, string path, bool covers) =>
        Assert.Equal(covers, new LiveOptionsBinding(typeof(TestOptions), path, (_, _) => []).Covers(key));
}

public sealed class TestOptions
{
    public bool NewFlow { get; set; }

    public bool Suggestions { get; set; }
}
