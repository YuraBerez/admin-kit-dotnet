using System.Globalization;
using System.Text.Json;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>Plan 3.2: the parse and the checks of every value type (the canonical text, the limits, the hard caps).</summary>
public sealed class ValueTypeTests
{
    private static FlagDeclaration Declare(Action<AdminFeatureFlagsBuilder> declare)
    {
        var settings = TestFlags.Settings(declare);
        Assert.Empty(settings.Problems);
        return Assert.Single(settings.Declarations);
    }

    private static (bool Ok, string Canonical, string? Error) Parse(FlagDeclaration declaration, string? text)
    {
        var ok = FlagValues.TryParse(declaration, text, out var canonical, out var error);
        return (ok, canonical, error);
    }

    [Theory]
    [InlineData("true", "true")]
    [InlineData(" False ", "false")]
    public void A_bool_parses_in_any_case(string text, string canonical) =>
        Assert.Equal((true, canonical, (string?)null), Parse(Declare(f => f.AddFlag("A:B")), text));

    [Theory]
    [InlineData("yes")]
    [InlineData("")]
    [InlineData(null)]
    public void A_bool_refuses_other_text(string? text) => Assert.False(Parse(Declare(f => f.AddFlag("A:B")), text).Ok);

    [Fact]
    public void A_string_keeps_its_text_and_allows_tab_and_line_feed()
    {
        var declaration = Declare(f => f.AddString("A:B"));

        Assert.Equal((true, "line 1\n\tline 2 Д", (string?)null), Parse(declaration, "line 1\n\tline 2 Д"));
        Assert.Equal((true, string.Empty, (string?)null), Parse(declaration, string.Empty));
    }

    [Theory]
    [InlineData("a\rb")]
    [InlineData("a\0b")]
    [InlineData("a\u001bb")]
    public void A_string_refuses_a_control_character(string text)
    {
        var (ok, _, error) = Parse(Declare(f => f.AddString("A:B")), text);

        Assert.False(ok);
        Assert.Equal("The text has a control character.", error);
    }

    [Fact]
    public void A_string_has_the_default_limit_of_1000_and_a_limit_of_the_declaration()
    {
        var plain = Declare(f => f.AddString("A:B"));
        var short5 = Declare(f => f.AddString("A:B", d => d.MaxLength = 5));

        Assert.True(Parse(plain, new string('x', 1000)).Ok);
        Assert.Equal("The text is longer than 1000 characters.", Parse(plain, new string('x', 1001)).Error);
        Assert.True(Parse(short5, "12345").Ok);
        Assert.Equal("The text is longer than 5 characters.", Parse(short5, "123456").Error);
        Assert.False(Parse(plain, null).Ok);
    }

    [Fact]
    public void A_string_is_never_longer_than_16_KB_as_UTF8()
    {
        var declaration = Declare(f => f.AddString("A:B", d => d.MaxLength = 16384));

        Assert.True(Parse(declaration, new string('x', 16384)).Ok);
        Assert.Equal("The text is longer than 16 KB.", Parse(declaration, new string('Д', 9000)).Error);
    }

    [Fact]
    public void A_string_pattern_must_match_and_a_slow_match_is_a_failure_not_a_hang()
    {
        var declaration = Declare(f => f.AddString("A:B", d => d.Pattern = "^[a-z]+$"));
        var slow = Declare(f => f.AddString("A:B", d => d.Pattern = "^(a+)+$"));

        Assert.True(Parse(declaration, "abc").Ok);
        Assert.Equal("The text does not match the required pattern.", Parse(declaration, "ABC").Error);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (ok, _, error) = Parse(slow, new string('a', 40) + "!");
        watch.Stop();
        Assert.False(ok);
        Assert.Equal("The text could not be checked against the required pattern.", error);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("42", "42")]
    [InlineData(" -7 ", "-7")]
    [InlineData("+5", "5")]
    [InlineData("9223372036854775807", "9223372036854775807")]
    public void An_integer_parses_to_the_invariant_text(string text, string canonical) =>
        Assert.Equal((true, canonical, (string?)null), Parse(Declare(f => f.AddInteger("A:B")), text));

    [Theory]
    [InlineData("1.5")]
    [InlineData("1e3")]
    [InlineData("1,000")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("9223372036854775808")]
    public void An_integer_refuses_other_text(string text) =>
        Assert.Equal("The value must be a whole number.", Parse(Declare(f => f.AddInteger("A:B")), text).Error);

    [Fact]
    public void An_integer_checks_the_limits()
    {
        var declaration = Declare(f => f.AddInteger("A:B", d => { d.Min = 10; d.Max = 100; }));

        Assert.True(Parse(declaration, "10").Ok);
        Assert.True(Parse(declaration, "100").Ok);
        Assert.Equal("The value must be at least 10.", Parse(declaration, "9").Error);
        Assert.Equal("The value must be at most 100.", Parse(declaration, "101").Error);
    }

    [Theory]
    [InlineData("1.50", "1.5")]
    [InlineData("0.30", "0.3")]
    [InlineData("1e2", "100")]
    [InlineData("-0", "0")]
    [InlineData("-0.0", "0")]
    [InlineData("12", "12")]
    [InlineData("-1.25", "-1.25")]
    [InlineData(" 0.5 ", "0.5")]
    public void A_number_parses_to_a_short_invariant_text(string text, string canonical) =>
        Assert.Equal((true, canonical, (string?)null), Parse(Declare(f => f.AddNumber("A:B")), text));

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1,5")]
    [InlineData("1 000")]
    [InlineData("")]
    [InlineData("1e400")]
    public void A_number_refuses_NaN_infinity_and_other_text(string text) =>
        Assert.False(Parse(Declare(f => f.AddNumber("A:B")), text).Ok);

    [Fact]
    public void A_number_uses_the_invariant_culture_whatever_the_culture_of_the_thread()
    {
        var declaration = Declare(f => f.AddNumber("A:B"));
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            Assert.Equal((true, "1.5", (string?)null), Parse(declaration, "1.5"));
            Assert.False(Parse(declaration, "1,5").Ok);
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }

    [Fact]
    public void A_number_checks_the_limits()
    {
        var declaration = Declare(f => f.AddNumber("A:B", d => { d.Min = 0m; d.Max = 0.5m; }));

        Assert.True(Parse(declaration, "0.5").Ok);
        Assert.Equal("The value must be at most 0.5.", Parse(declaration, "0.51").Error);
        Assert.Equal("The value must be at least 0.", Parse(declaration, "-0.01").Error);
    }

    [Fact]
    public void JSON_is_written_without_white_space_and_keeps_its_content()
    {
        var declaration = Declare(f => f.AddJson("A:B"));

        var (ok, canonical, _) = Parse(declaration, "{ \"a\": [1, 2.50, \"Д\"],\n \"b\": null }");

        Assert.True(ok);
        Assert.Equal("{\"a\":[1,2.50,\"Д\"],\"b\":null}", canonical);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("{'a':1}")]
    [InlineData("[1,]")]
    [InlineData("// c\n1")]
    [InlineData("{} {}")]
    public void JSON_refuses_text_that_is_not_one_JSON_value(string text) => Assert.False(Parse(Declare(f => f.AddJson("A:B")), text).Ok);

    [Fact]
    public void JSON_error_names_the_position_and_never_the_value()
    {
        var (_, _, error) = Parse(Declare(f => f.AddJson("A:B")), "{\n  \"secret-looking\": oops }");

        Assert.Equal("The JSON is not valid (line 2, position 21).", error);
    }

    [Fact]
    public void JSON_depth_is_at_most_32()
    {
        var declaration = Declare(f => f.AddJson("A:B", d => d.MaxBytes = 4096));

        Assert.True(Parse(declaration, new string('[', 32) + new string(']', 32)).Ok);
        Assert.False(Parse(declaration, new string('[', 33) + new string(']', 33)).Ok);
    }

    [Fact]
    public void JSON_size_has_a_limit_of_the_declaration_and_a_hard_cap_of_16_KB()
    {
        var small = Declare(f => f.AddJson("A:B", d => d.MaxBytes = 10));
        var plain = Declare(f => f.AddJson("A:B"));

        Assert.True(Parse(small, "[1,2,3,4]").Ok);
        Assert.Equal("The JSON is longer than 10 bytes.", Parse(small, "[1,2,3,4,5,6]").Error);
        Assert.True(Parse(plain, "\"" + new string('x', 16 * 1024 - 2) + "\"").Ok);
        Assert.False(Parse(plain, "\"" + new string('x', 16 * 1024) + "\"").Ok);
    }

    [Fact]
    public void JSON_can_be_checked_by_the_host_and_a_check_that_throws_counts_as_an_error()
    {
        var checks = Declare(f => f.AddJson("A:B", d => d.Validate = e => e.ValueKind == JsonValueKind.Array ? null : "Use an array."));
        var throwing = Declare(f => f.AddJson("A:B", d => d.Validate = _ => throw new InvalidOperationException("boom")));

        Assert.True(Parse(checks, "[1]").Ok);
        Assert.Equal("Use an array.", Parse(checks, "{}").Error);
        Assert.Equal("The value could not be checked.", Parse(throwing, "[1]").Error);
    }

    [Theory]
    [InlineData("bool", "TRUE", false)]
    [InlineData("bool", "true", true)]
    [InlineData("integer", "+5", false)]
    [InlineData("integer", "5", true)]
    [InlineData("number", "1.50", false)]
    [InlineData("number", "1.5", true)]
    public void A_stored_value_is_valid_only_in_its_canonical_form(string type, string value, bool valid)
    {
        var declaration = type switch
        {
            "bool" => Declare(f => f.AddFlag("A:B")),
            "integer" => Declare(f => f.AddInteger("A:B")),
            _ => Declare(f => f.AddNumber("A:B")),
        };

        Assert.Equal(valid, FlagValues.IsValidStored(declaration, type, value));
    }

    [Fact]
    public void A_stored_value_of_another_type_or_with_white_space_is_not_valid()
    {
        var json = Declare(f => f.AddJson("A:B"));

        Assert.False(FlagValues.IsValidStored(json, "string", "[1]"));
        Assert.False(FlagValues.IsValidStored(json, "json", "[1, 2]"));
        Assert.True(FlagValues.IsValidStored(json, "json", "[1,2]"));
    }

    [Fact]
    public void The_stored_names_round_trip()
    {
        foreach (var type in Enum.GetValues<FlagValueType>())
        {
            Assert.Equal(type, FlagValues.FromStoredName(FlagValues.StoredName(type)));
        }

        Assert.Null(FlagValues.FromStoredName("date"));
        Assert.Null(FlagValues.FromStoredName(null));
    }

    [Fact]
    public void Limits_report_a_range_that_does_not_fit_the_type()
    {
        Assert.Empty(FlagLimits.None.Problems(FlagValueType.String));
        Assert.Single(new FlagLimits(MaxLength: 0).Problems(FlagValueType.String));
        Assert.Single(new FlagLimits(MaxLength: 16385).Problems(FlagValueType.String));
        Assert.Single(new FlagLimits(MaxBytes: 16385).Problems(FlagValueType.Json));
        Assert.Single(new FlagLimits(10, 5).Problems(FlagValueType.Integer));
        Assert.Empty(new FlagLimits(10, 5).Problems(FlagValueType.Bool));
    }
}
