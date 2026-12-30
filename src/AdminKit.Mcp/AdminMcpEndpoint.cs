using AdminKit.Hosting;
using AdminKit.Mcp.Pipeline;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;

namespace AdminKit.Mcp;

/// <summary>The endpoint metadata of the AdminKit MCP endpoint, next to the branch marker.</summary>
internal sealed class AdminMcpEndpointMetadata
{
    public static readonly AdminMcpEndpointMetadata Instance = new();

    private AdminMcpEndpointMetadata()
    {
    }
}

/// <summary>The MCP endpoint <c>{prefix}/adminkit_mcp</c> in the admin branch (ADR-0024).</summary>
internal static class AdminMcpEndpoint
{
    /// <summary>The path below the admin prefix.</summary>
    public const string Pattern = "/" + McpModule.ModuleId;

    /// <summary>The registration of the branch endpoint seam.</summary>
    public static AdminBranchEndpoint Registration { get; } = new(Pattern, AdminMcpAuthentication.Scheme, AdminMcpAuthentication.Policy, Map);

    /// <summary>
    /// Runs the transport start checks (so <c>MapAdminKit</c> throws), then maps the stateless Streamable
    /// HTTP endpoint (<c>POST</c> only) with the AdminKit metadata and the per-request transport guard.
    /// </summary>
    internal static void Map(IEndpointRouteBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var services = group.ServiceProvider;
        var transport = services.GetRequiredService<IOptions<HttpServerTransportOptions>>().Value;
        services.GetRequiredService<AdminMcpSessionIsolation>().CheckTransport(transport);
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AdminMcpEndpoint));
        var mcp = group.MapMcp()
            .WithMetadata(AdminMcpEndpointMetadata.Instance)
            .ExcludeFromDescription();
        mcp.Add(endpoint => AdminMcpSessionIsolation.Guard(endpoint, transport, logger));

        // After the guard, so it wraps it: the call limit runs before the SDK handler reads the body.
        mcp.Add(McpCallLimits.Limit);
    }
}
