using System.Text.Json;
using System.Text.Json.Nodes;
using AdminKit.Mcp.Tools;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>The output of <c>get_audit_entry</c> and the rule that drops IP-named keys.</summary>
public sealed class AuditDetailTests
{
    private static readonly DateTimeOffset Now = AuditWorld.Start;

    [Theory]
    [InlineData("ip")]
    [InlineData("IP")]
    [InlineData("Ip")]
    [InlineData("remote_ip")]
    [InlineData("ip_address")]
    [InlineData("remoteIp")]
    [InlineData("remoteIP")]
    [InlineData("ipAddress")]
    [InlineData("IPAddress")]
    [InlineData("X-Ip")]
    [InlineData("client-ip-v4")]
    [InlineData("REMOTE_IP")]
    public void A_name_with_the_word_ip_is_an_ip_key(string name) => Assert.True(McpAuditJson.IsIpKey(name));

    [Theory]
    [InlineData("zip")]
    [InlineData("tip")]
    [InlineData("equip")]
    [InlineData("ipsum")]
    [InlineData("description")]
    [InlineData("Ipsum")]
    [InlineData("zipCode")]
    [InlineData("script")]
    [InlineData("")]
    [InlineData("name")]
    public void A_name_that_only_contains_the_letters_ip_is_not_an_ip_key(string name) => Assert.False(McpAuditJson.IsIpKey(name));

    [Fact]
    public void Only_top_level_keys_of_an_object_root_are_dropped_nested_keys_and_values_stay()
    {
        var node = McpAuditJson.Value("""{"ip":"203.0.113.1","remote_ip":"x","ipAddress":"y","zip":"12345","name":"n","nested":{"ip":"inner"},"text":"from 203.0.113.1"}""");

        var obj = Assert.IsType<JsonObject>(node);
        Assert.Equal(["zip", "name", "nested", "text"], obj.Select(p => p.Key));
        Assert.Equal("inner", obj["nested"]!["ip"]!.GetValue<string>());
        Assert.Equal("from 203.0.113.1", obj["text"]!.GetValue<string>());
    }

    [Fact]
    public void A_root_that_is_not_an_object_drops_nothing()
    {
        var array = McpAuditJson.Value("""[{"ip":"1.2.3.4"},"ip"]""");
        var scalar = McpAuditJson.Value("42");

        Assert.Equal("""[{"ip":"1.2.3.4"},"ip"]""", array!.ToJsonString());
        Assert.Equal(42, scalar!.GetValue<int>());
    }

    [Fact]
    public void Absent_is_null_and_text_that_is_not_JSON_is_a_string()
    {
        Assert.Null(McpAuditJson.Value(null));
        var text = McpAuditJson.Value("not json {ip: 1}");
        Assert.Equal(JsonValueKind.String, text!.GetValueKind());
        Assert.Equal("not json {ip: 1}", text.GetValue<string>());
    }

    [Fact]
    public async Task The_detail_has_the_page_fields_the_stored_JSON_as_values_and_changed_keys_without_ip()
    {
        await using var world = await AuditWorld.StartAsync();
        var id = await world.SeedAsync(Now.AddHours(-1), r =>
        {
            r.Ip = System.Net.IPAddress.Parse("203.0.113.9");
            r.Reason = "why";
            r.Before = """{"password":"***","ip":"203.0.113.1","remote_ip":"a","zip":"1","name":"old"}""";
            r.After = """{"password":"***","ip":"203.0.113.2","remote_ip":"b","zip":"2","name":"new"}""";
        });

        var (result, json) = await world.GetAsync(id);

        Assert.False(result.IsError ?? false);
        var data = json.GetProperty("data");
        Assert.Equal(
            ["id", "occurred_at", "actor_kind", "actor_id", "actor_name", "action", "target_type", "target_id", "state", "via", "module", "reason", "correlation_id", "before", "after", "changed_keys", "attempt_id", "result_id"],
            data.EnumerateObject().Select(p => p.Name));
        Assert.Equal("seed", data.GetProperty("module").GetString());
        Assert.Equal("why", data.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Object, data.GetProperty("before").ValueKind);
        Assert.Equal("***", data.GetProperty("before").GetProperty("password").GetString());
        Assert.Equal(["name", "zip"], data.GetProperty("after").EnumerateObject().Select(p => p.Name).Where(n => n != "password").Order());
        Assert.Equal(["name", "zip"], data.GetProperty("changed_keys").EnumerateArray().Select(k => k.GetString()));
        Assert.DoesNotContain("203.0.113", json.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"ip\"", json.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(AdminKit.Mcp.Pipeline.AdminMcpResult.Notice, json.GetProperty("notice").GetString());
    }

    [Fact]
    public async Task The_truncated_marker_passes_and_absent_values_are_null()
    {
        await using var world = await AuditWorld.StartAsync();
        var marker = await world.SeedAsync(Now.AddHours(-2), r => r.After = """{"_truncated":true,"bytes":20000}""");
        var none = await world.SeedAsync(Now.AddHours(-3));

        var (_, b) = await world.GetAsync(marker);
        var (_, c) = await world.GetAsync(none);

        var truncated = b.GetProperty("data").GetProperty("after");
        Assert.True(truncated.GetProperty("_truncated").GetBoolean());
        Assert.Equal(20000, truncated.GetProperty("bytes").GetInt32());
        Assert.Equal(JsonValueKind.Null, b.GetProperty("data").GetProperty("before").ValueKind);
        Assert.Equal(JsonValueKind.Null, c.GetProperty("data").GetProperty("after").ValueKind);
        Assert.Empty(c.GetProperty("data").GetProperty("changed_keys").EnumerateArray());
    }

    [Fact]
    public async Task An_array_root_stays_whole_in_the_tool_output()
    {
        await using var world = await AuditWorld.StartAsync();
        var id = await world.SeedAsync(Now.AddHours(-1), r => r.After = """[{"ip":"1.2.3.4"}]""");

        var (_, json) = await world.GetAsync(id);

        Assert.Equal("1.2.3.4", json.GetProperty("data").GetProperty("after")[0].GetProperty("ip").GetString());
    }

    [Fact]
    public async Task The_attempt_and_result_IDs_are_shown()
    {
        await using var world = await AuditWorld.StartAsync();
        var attempt = await world.SeedAsync(Now.AddHours(-2), r => r.Outcome = "attempted");
        var result = await world.SeedAsync(Now.AddHours(-1), r => r.AttemptId = attempt);

        var (_, a) = await world.GetAsync(attempt);
        var (_, b) = await world.GetAsync(result);

        Assert.Equal(result, a.GetProperty("data").GetProperty("result_id").GetInt64());
        Assert.Equal("attempted", a.GetProperty("data").GetProperty("state").GetString());
        Assert.Equal(attempt, b.GetProperty("data").GetProperty("attempt_id").GetInt64());
    }

    [Fact]
    public async Task The_get_tool_is_not_bound_by_the_31_day_window()
    {
        await using var world = await AuditWorld.StartAsync();
        var id = await world.SeedAsync(Now.AddDays(-200));

        var (_, json) = await world.GetAsync(id);

        Assert.Equal(id, json.GetProperty("data").GetProperty("id").GetInt64());
    }
}
