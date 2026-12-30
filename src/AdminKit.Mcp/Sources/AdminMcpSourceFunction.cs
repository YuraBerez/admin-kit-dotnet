using System.Text.Json;
using AdminKit.Mcp.Pipeline;
using AdminKit.ToolSources;
using Microsoft.Extensions.AI;

namespace AdminKit.Mcp.Sources;

/// <summary>
/// The function of one source tool. It checks the arguments that the SDK built, then runs the handler of the
/// definition with the request services. The schemas come from the definition, so the check and the schema
/// cannot drift apart.
/// </summary>
internal sealed class AdminMcpSourceFunction : AIFunction
{
    private readonly AdminMcpToolDefinition _definition;

    public AdminMcpSourceFunction(AdminMcpToolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definition = definition;
        JsonSchema = AdminMcpToolSchemas.Input(definition);
        ReturnJsonSchema = AdminMcpToolSchemas.Output(definition);
    }

    public override string Name => _definition.Name;

    public override string Description => _definition.Description;

    public override JsonElement JsonSchema { get; }

    public override JsonElement? ReturnJsonSchema { get; }

    public override JsonSerializerOptions JsonSerializerOptions => AdminMcpToolSchemas.Options;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var services = arguments.Services ?? throw new InvalidOperationException("AdminKit MCP: the call has no request services.");
        var values = AdminMcpArgumentValidator.Validate(_definition.Parameters, arguments);
        var data = await _definition.Handler(new AdminMcpToolCall(services, values), cancellationToken).ConfigureAwait(false);
        return AdminMcpResult.Ok(data);
    }
}
