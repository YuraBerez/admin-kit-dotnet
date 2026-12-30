using AdminKit.Mcp.Pipeline;
using AdminKit.ToolSources;

namespace AdminKit.Mcp.Sources;

/// <summary>Turns a tool definition of a package into the registration of the endpoint.</summary>
internal static class AdminMcpToolSourceAdapter
{
    /// <summary>The group of the feature flag tools; the opt-in is <c>FeatureFlags.AllowWrites</c>.</summary>
    public const string FeatureFlagsGroup = "feature_flags";

    /// <summary>
    /// The registration of <paramref name="definition"/>: the tool of its schemas, with the description and the
    /// notice, the kind of its access and the list rule: the opt-in of the group for a write tool and
    /// <see cref="AdminMcpListContext.MayUseAsync"/> of its permission. The same rule runs for <c>tools/list</c>
    /// and for a call by name.
    /// </summary>
    public static AdminMcpToolRegistration Register(AdminMcpToolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!Enum.IsDefined(definition.Access))
        {
            throw new InvalidOperationException($"AdminKit MCP: the tool '{definition.Name}' has no access.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Permission);
        var kind = definition.Access == AdminMcpToolAccess.Write ? AdminMcpToolKind.Write : AdminMcpToolKind.Read;
        return AdminMcpToolRegistration.Create(
            new AdminMcpSourceFunction(definition),
            definition.Name,
            definition.Description,
            kind,
            [definition.Handler.Method],
            async (context, cancellationToken) => GroupEnabled(context.Options, definition)
                && await context.MayUseAsync(definition.Permission, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>A read tool is on; a write tool is on when the host allows the writes of its group. An unknown group is off (fail closed).</summary>
    public static bool GroupEnabled(AdminMcpOptions options, AdminMcpToolDefinition definition) =>
        definition.Access == AdminMcpToolAccess.Read
        || (string.Equals(definition.Group, FeatureFlagsGroup, StringComparison.Ordinal) && options.FeatureFlags.AllowWrites);
}
