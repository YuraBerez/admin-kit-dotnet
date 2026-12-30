namespace AdminKit.Mcp;

/// <summary>The permission names of the MCP module.</summary>
internal static class McpPermissions
{
    /// <summary>Issue, list and revoke own tokens; every MCP call. Not sensitive: it is checked on every call.</summary>
    public const string Use = "adminkit_mcp.use";

    /// <summary>List and revoke the tokens of other admins.</summary>
    public const string ManageTokens = "adminkit_mcp.tokens.manage";
}

/// <summary>The module of the MCP server (ID <c>adminkit_mcp</c>, in the reserved prefix of ADR-0020).</summary>
internal sealed class McpModule : IAdminModule
{
    public const string ModuleId = "adminkit_mcp";

    public string Id => ModuleId;

    public string DisplayName => "MCP";

    public void Configure(IAdminModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .UseStrings<McpStrings>()
            .AddPermission(McpPermissions.Use, "Use the MCP server: issue, list and revoke own tokens, and call tools", AdminBuiltInRoles.None)
            .AddPermission(McpPermissions.ManageTokens, "List and revoke the MCP tokens of other admins", AdminBuiltInRoles.None, sensitive: true);
    }
}
