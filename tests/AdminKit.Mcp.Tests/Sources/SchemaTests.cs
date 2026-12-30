using System.Text.Json;
using AdminKit.Mcp.Sources;
using AdminKit.ToolSources;

namespace AdminKit.Mcp.Tests.Sources;

/// <summary>The schema renderer of source tools.</summary>
public sealed class SchemaTests
{
    [Fact]
    public void The_input_schema_is_strict_and_has_the_bounds_of_each_parameter_type()
    {
        var definition = new FakeSource().Tools[0];

        var schema = AdminMcpToolSchemas.Input(definition);

        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["n"], schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        var s = schema.GetProperty("properties").GetProperty("s");
        Assert.Equal(("string", 1, 8), (s.GetProperty("type").GetString(), s.GetProperty("minLength").GetInt32(), s.GetProperty("maxLength").GetInt32()));
        Assert.Contains("UTF-8 bytes", s.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Equal("boolean", schema.GetProperty("properties").GetProperty("b").GetProperty("type").GetString());
    }

    [Fact]
    public void A_definition_with_no_required_parameter_has_no_required_list()
    {
        var definition = new AdminMcpToolDefinition("t", "d", AdminMcpToolAccess.Read, "g", "p", [], typeof(ProbeData), (_, _) => Task.FromResult<object>(new ProbeData { N = 1 }));

        var schema = AdminMcpToolSchemas.Input(definition);

        Assert.False(schema.TryGetProperty("required", out _));
    }

    [Fact]
    public void The_output_schema_has_data_and_notice_and_the_data_schema_comes_from_the_type()
    {
        var schema = AdminMcpToolSchemas.Output(new FakeSource().Tools[0]);

        var data = schema.GetProperty("properties").GetProperty("data");
        Assert.True(schema.GetProperty("properties").TryGetProperty("notice", out _));
        Assert.True(data.GetProperty("properties").TryGetProperty("n", out _));
        Assert.False(data.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["n"], data.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void A_registration_of_a_source_tool_keeps_its_handler_as_the_scan_root()
    {
        var definition = new FakeSource().Tools[0];

        var registration = AdminMcpToolSourceAdapter.Register(definition);

        Assert.Equal([definition.Handler.Method], registration.Methods);
        Assert.Equal(AdminKit.Mcp.Pipeline.AdminMcpToolKind.Read, registration.Kind);
        Assert.EndsWith(AdminMcpToolRegistration.Notice, registration.Tool.ProtocolTool.Description, StringComparison.Ordinal);
        Assert.Equal(AdminKit.Mcp.Pipeline.AdminMcpToolKind.Write, AdminMcpToolSourceAdapter.Register(new FakeSource().Tools[1]).Kind);
    }

    [Fact]
    public void A_duplicate_tool_name_across_a_source_and_a_registration_fails_at_start()
    {
        var source = new FakeSource();
        var clash = AdminMcpToolSourceAdapter.Register(source.Tools[0]);

        Assert.Throws<InvalidOperationException>(() => new AdminMcpTools([clash], [source]));
        Assert.Equal(4, new AdminMcpTools([], [source]).Registrations.Count);
    }

    [Fact]
    public void A_definition_with_no_permission_or_access_is_refused()
    {
        var tool = new FakeSource().Tools[0];

        Assert.ThrowsAny<ArgumentException>(() => AdminMcpToolSourceAdapter.Register(tool with { Permission = " " }));
        Assert.Throws<InvalidOperationException>(() => AdminMcpToolSourceAdapter.Register(tool with { Access = 0 }));
        Assert.Throws<ArgumentNullException>(() => AdminMcpToolSourceAdapter.Register(null!));
    }
}
