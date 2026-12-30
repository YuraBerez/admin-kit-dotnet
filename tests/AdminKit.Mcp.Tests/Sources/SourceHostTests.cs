using System.Text.Json;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tokens;
using ModelContextProtocol.Protocol;

namespace AdminKit.Mcp.Tests.Sources;

/// <summary>A tool source on an in-process host with the SDK client: schemas, argument checks, the list rule, the envelope.</summary>
public sealed class SourceHostTests
{
    [Fact]
    public async Task A_source_tool_is_listed_with_the_notice_a_strict_input_schema_and_an_output_schema_with_data_and_notice()
    {
        await using var host = await FlagHost.StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var tools = await client.ListToolsAsync();
        var read = tools.Single(t => t.Name == "probe_read").ProtocolTool;

        Assert.EndsWith(AdminMcpToolRegistration.Notice, read.Description, StringComparison.Ordinal);
        Assert.False(read.InputSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["n"], read.InputSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        var n = read.InputSchema.GetProperty("properties").GetProperty("n");
        Assert.Equal("integer", n.GetProperty("type").GetString());
        Assert.Equal((0, 100), (n.GetProperty("minimum").GetInt32(), n.GetProperty("maximum").GetInt32()));
        var properties = read.OutputSchema!.Value.GetProperty("properties");
        Assert.True(properties.TryGetProperty("data", out _));
        Assert.True(properties.TryGetProperty("notice", out _));
        Assert.True(read.Annotations!.ReadOnlyHint);
    }

    [Fact]
    public async Task A_read_source_tool_runs_and_returns_the_envelope()
    {
        await using var host = await FlagHost.StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, json) = await FlagHost.CallAsync(client, "probe_read", new() { ["n"] = 7, ["s"] = "héllo", ["b"] = true });

        Assert.False(result.IsError ?? false, json.GetRawText());
        var data = json.GetProperty("data");
        Assert.Equal(7, data.GetProperty("n").GetInt32());
        Assert.Equal("héllo", data.GetProperty("s").GetString());
        Assert.True(data.GetProperty("b").GetBoolean());
        Assert.Equal(AdminMcpResult.Notice, json.GetProperty("notice").GetString());
        Assert.Equal(1, host.Services.GetRequiredService<SourceProbe>().Reads);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"n":-1}""")]
    [InlineData("""{"n":101}""")]
    [InlineData("""{"n":1.0}""")]
    [InlineData("""{"n":1e0}""")]
    [InlineData("""{"n":-0}""")]
    [InlineData("""{"n":2147483648}""")]
    [InlineData("""{"n":"1"}""")]
    [InlineData("""{"n":null}""")]
    [InlineData("""{"n":1,"s":null}""")]
    [InlineData("""{"n":1,"s":""}""")]
    [InlineData("""{"n":1,"s":"123456789"}""")]
    [InlineData("""{"n":1,"s":"ééééé"}""")]
    [InlineData("""{"n":1,"s":5}""")]
    [InlineData("""{"n":1,"b":"true"}""")]
    [InlineData("""{"n":1,"b":null}""")]
    [InlineData("""{"n":1,"extra":1}""")]
    public async Task Every_argument_rule_is_invalid_argument_and_the_handler_does_not_run(string arguments)
    {
        await using var host = await FlagHost.StartAsync();

        var response = await FlagHost.RawCallAsync(host, "probe_read", arguments);

        var result = response.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean(), response.GetRawText());
        var error = result.GetProperty("structuredContent").GetProperty("error");
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, error.GetProperty("code").GetString());
        Assert.Equal(0, host.Services.GetRequiredService<SourceProbe>().Reads);
        var failed = Assert.Single(await Pipeline.TestTools.AuditAsync(host, McpAuditActions.ToolCall));
        Assert.Equal("failed", failed.Outcome.ToString());
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, failed.Reason);
    }

    [Fact]
    public async Task The_refusal_names_the_property_of_the_definition_and_never_a_value_or_an_unknown_name()
    {
        await using var host = await FlagHost.StartAsync();

        var wrong = await FlagHost.RawCallAsync(host, "probe_read", """{"n":"secret-value-123"}""");
        var unknown = await FlagHost.RawCallAsync(host, "probe_read", """{"n":1,"injected_name_abc":1}""");

        var wrongError = wrong.GetProperty("result").GetProperty("structuredContent").GetProperty("error");
        Assert.Equal("n", wrongError.GetProperty("property").GetString());
        Assert.DoesNotContain("secret-value-123", wrong.GetRawText(), StringComparison.Ordinal);
        var unknownError = unknown.GetProperty("result").GetProperty("structuredContent").GetProperty("error");
        Assert.False(unknownError.TryGetProperty("property", out _));
        Assert.DoesNotContain("injected_name_abc", unknown.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public async Task The_bounds_of_an_integer_pass(int n)
    {
        await using var host = await FlagHost.StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, _) = await FlagHost.CallAsync(client, "probe_read", new() { ["n"] = n });

        Assert.False(result.IsError ?? false);
        Assert.Equal(n, host.Services.GetRequiredService<SourceProbe>().LastInt);
    }

    // Duplicate properties: the SDK builds the arguments, and the last value wins. The validator and the
    // handler read those arguments only, so the checked value is the executed value. Both SDK legs run this.
    [Fact]
    public async Task A_duplicate_property_validates_and_runs_as_the_last_value()
    {
        await using var host = await FlagHost.StartAsync();

        var response = await FlagHost.RawCallAsync(host, "probe_read", """{"n":1,"n":2,"s":"a","s":"b"}""");

        Assert.False(response.GetProperty("result").TryGetProperty("isError", out var isError) && isError.GetBoolean(), response.GetRawText());
        var probe = host.Services.GetRequiredService<SourceProbe>();
        Assert.Equal((2, "b"), (probe.LastInt, probe.LastString));
    }

    [Fact]
    public async Task A_duplicate_property_whose_last_value_is_null_is_refused()
    {
        await using var host = await FlagHost.StartAsync();

        var response = await FlagHost.RawCallAsync(host, "probe_read", """{"n":1,"n":null}""");

        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, response.GetProperty("result").GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, host.Services.GetRequiredService<SourceProbe>().Reads);
    }

    [Fact]
    public async Task A_duplicate_property_whose_last_value_is_not_valid_is_refused_even_when_the_first_is_valid()
    {
        await using var host = await FlagHost.StartAsync();

        var response = await FlagHost.RawCallAsync(host, "probe_read", """{"n":1,"n":500}""");

        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, response.GetProperty("result").GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, host.Services.GetRequiredService<SourceProbe>().Reads);
    }

    [Fact]
    public async Task The_write_group_rule_lists_a_write_tool_of_a_known_group_only_when_the_host_allows_it()
    {
        await using var allowed = await FlagHost.StartAsync(allowWrites: true);
        await using var denied = await FlagHost.StartAsync(allowWrites: false);
        await using var allowedClient = await allowed.McpClientAsync(McpHost.Endpoint);
        await using var deniedClient = await denied.McpClientAsync(McpHost.Endpoint);

        var on = (await allowedClient.ListToolsAsync()).Select(t => t.Name).ToList();
        var off = (await deniedClient.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Contains("probe_write", on);
        Assert.DoesNotContain("probe_other", on);
        Assert.DoesNotContain("probe_write", off);
        Assert.Contains("probe_read", off);
    }

    [Fact]
    public async Task A_hidden_source_tool_called_by_name_is_tool_unavailable_with_a_failed_entry_and_no_handler()
    {
        await using var host = await FlagHost.StartAsync(allowWrites: false);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, json) = await FlagHost.CallAsync(client, "probe_write", new() { ["n"] = 1 });
        var (_, other) = await FlagHost.CallAsync(client, "probe_needs_permission");

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, Pipeline.TestTools.Code(json));
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, Pipeline.TestTools.Code(other));
        Assert.Equal(0, host.Services.GetRequiredService<SourceProbe>().Writes);
        var entries = await Pipeline.TestTools.AuditAsync(host, McpAuditActions.ToolCall);
        Assert.All(entries, e => Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, e.Reason));
    }

    [Fact]
    public async Task A_write_tool_of_an_unknown_group_is_never_listed_and_never_runs()
    {
        await using var host = await FlagHost.StartAsync(allowWrites: true);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (_, json) = await FlagHost.CallAsync(client, "probe_other", new() { ["n"] = 1 });

        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, Pipeline.TestTools.Code(json));
        Assert.Equal(0, host.Services.GetRequiredService<SourceProbe>().Writes);
    }

    [Fact]
    public async Task A_source_write_tool_gets_the_pipeline_gates_read_only_limit_and_re_check()
    {
        await using var host = await FlagHost.StartAsync(mcp: m => m.RateLimits.WriteCallsPerMinute = 3);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var toggle = host.Services.GetRequiredService<TokenSwitch>();

        var (first, _) = await FlagHost.CallAsync(client, "probe_write", new() { ["n"] = 1 });
        toggle.Revoked = true;
        var (_, revoked) = await FlagHost.CallAsync(client, "probe_write", new() { ["n"] = 1 });
        toggle.Revoked = false;
        await FlagHost.CallAsync(client, "probe_write", new() { ["n"] = 1 });
        var (_, limited) = await FlagHost.CallAsync(client, "probe_write", new() { ["n"] = 1 });

        Assert.False(first.IsError ?? false);
        Assert.Equal(AdminMcpErrorCodes.TokenNotValid, Pipeline.TestTools.Code(revoked));
        Assert.Equal(AdminMcpErrorCodes.RateLimited, Pipeline.TestTools.Code(limited));
        Assert.Equal(2, host.Services.GetRequiredService<SourceProbe>().Writes);
        Assert.Equal(1, (await Pipeline.TestTools.AuditAsync(host, McpAuditActions.ToolCall)).Count(e => e.Reason == AdminMcpErrorCodes.TokenNotValid));
    }

    [Fact]
    public async Task The_published_input_schema_is_the_one_rendered_from_the_definition()
    {
        await using var host = await FlagHost.StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var definition = new FakeSource().Tools[0];

        var listed = (await client.ListToolsAsync()).Single(t => t.Name == "probe_read").ProtocolTool.InputSchema;

        Assert.Equal(JsonSerializer.Serialize(AdminKit.Mcp.Sources.AdminMcpToolSchemas.Input(definition)), JsonSerializer.Serialize(listed));
    }
}
