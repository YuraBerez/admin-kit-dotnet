using System.Text.Json;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Sources;
using AdminKit.ToolSources;

namespace AdminKit.Mcp.Tests.Sources;

/// <summary>The argument rules of source tools, on the values that the SDK builds (<see cref="JsonElement"/>).</summary>
public sealed class ArgumentValidatorTests
{
    private static readonly IReadOnlyList<AdminMcpToolParameter> Parameters =
    [
        new("text", AdminMcpParameterType.String, "A text.", Required: false) { MinLength = 1, MaxLength = 4, LengthUnit = AdminMcpLengthUnit.Utf16CodeUnits },
        new("bytes", AdminMcpParameterType.String, "Bytes.", Required: false) { MaxLength = 4, LengthUnit = AdminMcpLengthUnit.Utf8Bytes },
        new("n", AdminMcpParameterType.Integer, "A number.", Required: false) { Minimum = 0, Maximum = 10 },
        new("on", AdminMcpParameterType.Boolean, "A switch.", Required: false),
        new("must", AdminMcpParameterType.Integer, "Required.") { Minimum = 0, Maximum = 10 },
    ];

    [Fact]
    public void Valid_arguments_come_back_as_string_bool_and_int()
    {
        var values = Validate("""{"text":"abcd","bytes":"abcd","n":10,"on":true,"must":0}""");

        Assert.Equal(("abcd", "abcd", 10, true, 0), ((string)values["text"], (string)values["bytes"], (int)values["n"], (bool)values["on"], (int)values["must"]));
    }

    [Theory]
    [InlineData("""{"must":1.0}""")]
    [InlineData("""{"must":1.5}""")]
    [InlineData("""{"must":1e0}""")]
    [InlineData("""{"must":1E1}""")]
    [InlineData("""{"must":-0}""")]
    [InlineData("""{"must":-1}""")]
    [InlineData("""{"must":11}""")]
    [InlineData("""{"must":99999999999}""")]
    [InlineData("""{"must":"1"}""")]
    [InlineData("""{"must":true}""")]
    [InlineData("""{"must":null}""")]
    [InlineData("""{"must":[1]}""")]
    [InlineData("""{"must":{"a":1}}""")]
    [InlineData("""{}""")]
    [InlineData("""{"must":1,"on":"false"}""")]
    [InlineData("""{"must":1,"on":0}""")]
    [InlineData("""{"must":1,"on":null}""")]
    [InlineData("""{"must":1,"text":""}""")]
    [InlineData("""{"must":1,"text":"abcde"}""")]
    [InlineData("""{"must":1,"text":null}""")]
    [InlineData("""{"must":1,"text":1}""")]
    [InlineData("""{"must":1,"bytes":"abcde"}""")]
    [InlineData("""{"must":1,"bytes":"éé€"}""")]
    [InlineData("""{"must":1,"bytes":"😀a"}""")]
    [InlineData("""{"must":1,"unknown":1}""")]
    [InlineData("""{"must":1,"Text":"a"}""")]
    public void A_rule_that_fails_is_invalid_argument(string json)
    {
        var refusal = Assert.Throws<AdminMcpRefusal>(() => Validate(json));

        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, refusal.Code);
    }

    [Theory]
    [InlineData("""{"must":1,"bytes":"😀"}""")]
    [InlineData("""{"must":1,"bytes":"éé"}""")]
    [InlineData("""{"must":1,"bytes":""}""")]
    [InlineData("""{"must":1,"text":"👨👩"}""")]
    [InlineData("""{"must":1,"text":"éééé"}""")]
    [InlineData("""{"must":1,"text":"éé"}""")]
    public void The_bound_of_each_unit_passes(string json)
    {
        Assert.NotEmpty(Validate(json));
    }

    [Fact]
    public void A_combining_sequence_counts_its_code_units_not_its_graphemes()
    {
        // "e" + U+0301 twice is 4 UTF-16 code units (2 graphemes); three of them are 6 and over the bound.
        Assert.Throws<AdminMcpRefusal>(() => Validate("""{"must":1,"text":"ééé"}"""));
    }

    [Theory]
    [InlineData("""{"must":1,"text":"\ud800"}""")]
    [InlineData("""{"must":1,"text":"\udc00a"}""")]
    [InlineData("""{"must":1,"text":"a\ud800"}""")]
    [InlineData("""{"must":1,"text":"\ud800\ud800"}""")]
    public void A_lone_surrogate_is_refused(string json)
    {
        Assert.Throws<AdminMcpRefusal>(() => Validate(json));
    }

    [Fact]
    public void A_valid_surrogate_pair_is_accepted()
    {
        Assert.Equal("😀", (string)Validate("""{"must":1,"text":"😀"}""")["text"]);
    }

    [Fact]
    public void HasLoneSurrogate_finds_an_unpaired_surrogate()
    {
        // Built in code: a lone surrogate in an attribute argument does not survive the metadata.
        Assert.False(AdminMcpArgumentValidator.HasLoneSurrogate("a"));
        Assert.False(AdminMcpArgumentValidator.HasLoneSurrogate("\U0001F600"));
        Assert.True(AdminMcpArgumentValidator.HasLoneSurrogate(new string([(char)0xD800])));
        Assert.True(AdminMcpArgumentValidator.HasLoneSurrogate(new string([(char)0xDC00])));
        Assert.True(AdminMcpArgumentValidator.HasLoneSurrogate(new string([(char)0xDC00, (char)0xD800])));
        Assert.True(AdminMcpArgumentValidator.HasLoneSurrogate(new string(['a', (char)0xD800, 'b'])));
    }

    [Fact]
    public void A_missing_required_argument_names_the_property_and_a_value_is_never_named()
    {
        var missing = Assert.Throws<AdminMcpRefusal>(() => Validate("""{"text":"a"}"""));
        var wrong = Assert.Throws<AdminMcpRefusal>(() => Validate("""{"must":"secret-123"}"""));
        var unknown = Assert.Throws<AdminMcpRefusal>(() => Validate("""{"must":1,"secret_name":1}"""));

        Assert.Equal("must", missing.Property);
        Assert.Equal("must", wrong.Property);
        Assert.Null(unknown.Property);
        Assert.DoesNotContain("secret", wrong.FixedMessage + wrong.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", unknown.FixedMessage + unknown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_that_is_not_a_JsonElement_is_refused()
    {
        var arguments = new Dictionary<string, object?> { ["must"] = 1 };

        Assert.Throws<AdminMcpRefusal>(() => AdminMcpArgumentValidator.Validate(Parameters, arguments));
    }

    private static IReadOnlyDictionary<string, object> Validate(string json)
    {
        using var document = JsonDocument.Parse(json);
        var arguments = document.RootElement.EnumerateObject().Select(p => new KeyValuePair<string, object?>(p.Name, p.Value.Clone())).ToList();
        return AdminMcpArgumentValidator.Validate(Parameters, arguments);
    }
}
