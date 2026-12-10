using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>Plan 9: what the client endpoint gives: public keys only, typed values, no metadata (FF22, the body part).</summary>
public sealed class RemoteConfigBodyTests
{
    private static async Task<JsonElement> BodyAsync(Action<AdminFeatureFlagsBuilder> declare, IDictionary<string, string?>? lower = null, params FlagRow[] rows)
    {
        var flags = new AdminFeatureFlagsBuilder();
        declare(flags);
        var settings = flags.Build(readerMode: false);
        Assert.Empty(settings.Problems);
        var store = new MemoryFlagStore();
        foreach (var row in rows)
        {
            store.Add(row);
        }

        var parts = PageHarness.Parts(settings, flags, store, new TestAuthorization(), lower);
        await parts.Poller.RefreshAsync(CancellationToken.None);
        var body = new RemoteConfigBody(settings, parts.Configuration, parts.Poller, NullLogger<RemoteConfigBody>.Instance).Build();
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    public async Task Only_public_keys_go_out_with_their_JSON_types_and_the_declared_keys_by_full_key()
    {
        var json = await BodyAsync(
            f => f
                .AddString("Banner:Text", d => d.Public = true)
                .AddFlag("Search:Suggestions", d => d.Public = true)
                .AddInteger("Search:PageSize", d => d.Public = true)
                .AddNumber("Pricing:Discount", d => d.Public = true)
                .AddJson("Home:Sections", d => d.Public = true)
                .AddString("Private:Text")
                .AddFlag("Private:Flag"),
            new Dictionary<string, string?>
            {
                ["Banner:Text"] = "Hello",
                ["Search:Suggestions"] = "true",
                ["Search:PageSize"] = "20",
                ["Pricing:Discount"] = "0.25",
                ["Home:Sections"] = "[{\"a\":1}]",
                ["Private:Text"] = "secret-ish",
                ["Private:Flag"] = "true",
            });

        var values = json.GetProperty("values");
        Assert.Equal(["Banner:Text", "Home:Sections", "Pricing:Discount", "Search:PageSize", "Search:Suggestions"], values.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Hello", values.GetProperty("Banner:Text").GetString());
        Assert.True(values.GetProperty("Search:Suggestions").GetBoolean());
        Assert.Equal(20, values.GetProperty("Search:PageSize").GetInt64());
        Assert.Equal(0.25m, values.GetProperty("Pricing:Discount").GetDecimal());
        Assert.Equal(1, values.GetProperty("Home:Sections")[0].GetProperty("a").GetInt32());
        Assert.Equal(["values"], json.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task The_code_default_is_used_when_the_configuration_has_no_value_and_a_key_with_no_value_is_left_out()
    {
        var json = await BodyAsync(f => f
            .AddString("Banner:Text", d => { d.Public = true; d.Default = "Default text"; })
            .AddString("Banner:Empty", d => d.Public = true));

        var values = json.GetProperty("values");
        Assert.Equal("Default text", values.GetProperty("Banner:Text").GetString());
        Assert.False(values.TryGetProperty("Banner:Empty", out _));
    }

    [Fact]
    public async Task A_value_that_does_not_parse_as_its_type_is_left_out()
    {
        var json = await BodyAsync(
            f => f.AddInteger("Search:PageSize", d => d.Public = true).AddInteger("Search:Other", d => d.Public = true),
            new Dictionary<string, string?> { ["Search:PageSize"] = "many", ["Search:Other"] = "5" });

        Assert.Equal(["Search:Other"], json.GetProperty("values").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task A_public_dynamic_key_goes_out_by_its_full_key_and_a_private_one_does_not()
    {
        var publicSchema = new DynamicSchema(FlagValueType.String, FlagLimits.None, "Banner", true).ToJson();
        var privateSchema = new DynamicSchema(FlagValueType.Integer, FlagLimits.None, null, false).ToJson();
        var json = await BodyAsync(
            f => f.AllowDynamicKeys().AddString("Banner:Text", d => d.Public = true),
            new Dictionary<string, string?> { ["Banner:Text"] = "Hello" },
            TestFlags.Row("RemoteConfig:Promo:Text", "On sale", "string", "dynamic", schema: publicSchema),
            TestFlags.Row("RemoteConfig:Hidden", "5", "integer", "dynamic", schema: privateSchema));

        var values = json.GetProperty("values");
        Assert.Equal(["Banner:Text", "RemoteConfig:Promo:Text"], values.EnumerateObject().Select(p => p.Name));
        Assert.Equal("On sale", values.GetProperty("RemoteConfig:Promo:Text").GetString());
    }

    [Fact]
    public async Task A_dynamic_key_that_a_deploy_value_shadows_gives_the_deploy_value()
    {
        var schema = new DynamicSchema(FlagValueType.String, FlagLimits.None, null, true).ToJson();
        var json = await BodyAsync(
            f => f.AllowDynamicKeys(),
            new Dictionary<string, string?> { ["RemoteConfig:Promo"] = "From appsettings" },
            TestFlags.Row("RemoteConfig:Promo", "Dynamic", "string", "dynamic", schema: schema));

        Assert.Empty(json.GetProperty("values").EnumerateObject());
    }

    [Fact]
    public async Task The_body_is_the_same_bytes_for_the_same_values_so_the_ETag_is_stable()
    {
        static Task<JsonElement> Make() => BodyAsync(f => f.AddString("B:One", d => d.Public = true).AddString("A:Two", d => d.Public = true), new Dictionary<string, string?> { ["A:Two"] = "2", ["B:One"] = "1" });

        Assert.Equal((await Make()).GetRawText(), (await Make()).GetRawText());
    }
}
