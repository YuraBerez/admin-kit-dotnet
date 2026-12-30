using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tokens;
using AdminKit.ToolSources;

namespace AdminKit.Mcp.Tests.Sources;

/// <summary>What the handlers of <see cref="FakeSource"/> saw.</summary>
internal sealed class SourceProbe
{
    public int Reads;
    public int Writes;
    public string? LastString;
    public int? LastInt;
    public bool? LastBool;
}

/// <summary>The data of the fake tools.</summary>
internal sealed class ProbeData
{
    public required int N { get; init; }

    public string? S { get; init; }

    public bool? B { get; init; }
}

/// <summary>A source with a read tool and two write tools (one with the flags group, one with an unknown group).</summary>
internal sealed class FakeSource : IAdminMcpToolSource
{
    public IReadOnlyList<AdminMcpToolDefinition> Tools { get; } =
    [
        new("probe_read", "Reads the probe.", AdminMcpToolAccess.Read, "probe", "adminkit_mcp.use", Parameters(), typeof(ProbeData), ReadAsync),
        new("probe_write", "Writes the probe.", AdminMcpToolAccess.Write, "feature_flags", "adminkit_mcp.use", Parameters(), typeof(ProbeData), WriteAsync),
        new("probe_other", "A write of an unknown group.", AdminMcpToolAccess.Write, "other", "adminkit_mcp.use", Parameters(), typeof(ProbeData), WriteAsync),
        new("probe_needs_permission", "Needs a permission that no admin has.", AdminMcpToolAccess.Read, "probe", "entities.missing.read", [], typeof(ProbeData), ReadAsync),
    ];

    public static IReadOnlyList<AdminMcpToolParameter> Parameters() =>
    [
        new("n", AdminMcpParameterType.Integer, "A number.") { Minimum = 0, Maximum = 100 },
        new("s", AdminMcpParameterType.String, "A text.", Required: false) { MinLength = 1, MaxLength = 8, LengthUnit = AdminMcpLengthUnit.Utf8Bytes },
        new("b", AdminMcpParameterType.Boolean, "A switch.", Required: false),
    ];

    private static Task<object> ReadAsync(AdminMcpToolCall call, CancellationToken cancellationToken) => Run(call, write: false);

    private static Task<object> WriteAsync(AdminMcpToolCall call, CancellationToken cancellationToken) => Run(call, write: true);

    private static Task<object> Run(AdminMcpToolCall call, bool write)
    {
        var probe = call.Services.GetRequiredService<SourceProbe>();
        if (write)
        {
            Interlocked.Increment(ref probe.Writes);
        }
        else
        {
            Interlocked.Increment(ref probe.Reads);
        }

        probe.LastInt = call.Has("n") ? call.GetInt("n", 0) : null;
        probe.LastString = call.GetStringOrNull("s");
        probe.LastBool = call.Has("b") ? call.GetBool("b") : null;
        return Task.FromResult<object>(new ProbeData { N = call.GetInt("n", 0), S = probe.LastString, B = probe.LastBool });
    }
}
