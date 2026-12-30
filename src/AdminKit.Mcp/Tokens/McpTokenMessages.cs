using Microsoft.Extensions.Localization;

namespace AdminKit.Mcp.Tokens;

/// <summary>The text for a refused token request. The text comes from the code, never from the exception message.</summary>
internal static class McpTokenMessages
{
    public static string For(IStringLocalizer<McpStrings> strings, string code) => strings[code switch
    {
        McpTokenException.NameInvalid => "McpErrorNameInvalid",
        McpTokenException.LifetimeNotAllowed => "McpErrorLifetime",
        McpTokenException.TooManyTokens => "McpErrorTooMany",
        McpTokenException.SessionEnded => "McpErrorSessionEnded",
        McpTokenException.NotFound => "McpErrorNotFound",
        _ => "McpErrorGeneric",
    }];
}
