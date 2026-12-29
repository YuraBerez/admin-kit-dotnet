using System.Collections.Frozen;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp;

/// <summary>
/// One AdminKit tool. It is a DI registration of this type, never of <see cref="McpServerTool"/>, so the
/// SDK does not collect it into the tools of a host <c>MapMcp</c> endpoint (ADR-0024, "Isolation from a
/// host MCP server").
/// </summary>
/// <param name="Tool">The tool.</param>
internal sealed record AdminMcpToolRegistration(McpServerTool Tool);

/// <summary>The tools of the AdminKit MCP endpoint: the only tools that its requests can list or call.</summary>
internal sealed class AdminMcpTools
{
    private readonly FrozenDictionary<string, McpServerTool> _byName;

    public AdminMcpTools(IEnumerable<AdminMcpToolRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        var byName = new Dictionary<string, McpServerTool>(StringComparer.Ordinal);
        foreach (var registration in registrations)
        {
            var name = registration.Tool.ProtocolTool.Name;
            if (!byName.TryAdd(name, registration.Tool))
            {
                throw new InvalidOperationException($"AdminKit MCP: the tool name '{name}' is registered more than once.");
            }
        }

        _byName = byName.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>The tools.</summary>
    public IReadOnlyCollection<McpServerTool> All => _byName.Values;

    /// <summary>A new collection with the tools, for the options of one request.</summary>
    public McpServerPrimitiveCollection<McpServerTool> NewCollection()
    {
        var collection = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in _byName.Values)
        {
            collection.Add(tool);
        }

        return collection;
    }

    /// <summary>True when <paramref name="primitive"/> is the AdminKit tool instance of the name <paramref name="name"/>.</summary>
    public bool IsOwn(IMcpServerPrimitive? primitive, string? name) =>
        name is not null && primitive is McpServerTool tool && _byName.TryGetValue(name, out var own) && ReferenceEquals(own, tool);
}
