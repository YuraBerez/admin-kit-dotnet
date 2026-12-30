using Microsoft.Extensions.Localization;

// The host's LocalizationOptions.ResourcesPath is global. These attributes keep the lookup at
// Resources/McpStrings.resx whatever the host sets.
[assembly: ResourceLocation("Resources")]
[assembly: RootNamespace("AdminKit.Mcp")]

namespace AdminKit.Mcp;

/// <summary>The marker type of the resources of the MCP module (neutral = English).</summary>
internal sealed class McpStrings
{
    private McpStrings()
    {
    }
}
