using System.Buffers.Text;
using System.Security.Cryptography;
using AdminKit.Auth;
using AdminKit.Data;

namespace AdminKit.Mcp.Tokens;

/// <summary>
/// The text of an MCP token (ADR-0024): <c>akmcp_</c> and 32 random bytes as base64url, 49 characters.
/// The database keeps the SHA-256 of the full text and the first 12 characters. A random 256-bit
/// secret needs no slow hash: a brute force is not possible, and a slow hash would cost CPU on each
/// request and need a salt (no lookup by index).
/// </summary>
internal static class McpTokenFormat
{
    public const string Start = "akmcp_";

    /// <summary>The length of a token: the start and 43 base64url characters.</summary>
    public const int Length = 49;

    /// <summary>A new token, its hash and its display prefix.</summary>
    public static (string Token, byte[] Hash, string Prefix) Create()
    {
        var token = Start + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(AdminSecrets.TokenBytes));
        return (token, Hash(token), PrefixOf(token));
    }

    /// <summary>The SHA-256 of the UTF-8 text, as the row keeps it.</summary>
    public static byte[] Hash(string token) => AdminSecrets.HashToken(token);

    /// <summary>The first 12 characters, for display only.</summary>
    public static string PrefixOf(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token[..AdminMcpToken.PrefixLength];
    }

    /// <summary>
    /// True when <paramref name="value"/> has the shape of a token: the length, the start and the base64url
    /// alphabet. No database read is done for a value of another shape.
    /// </summary>
    public static bool IsWellFormed(ReadOnlySpan<char> value)
    {
        if (value.Length != Length || !value.StartsWith(Start, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var c in value[Start.Length..])
        {
            if (c is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The token of an <c>Authorization</c> header value <c>Bearer &lt;token&gt;</c> (the scheme in any case),
    /// or null for another scheme or a value that is not well formed.
    /// </summary>
    public static string? FromHeader(string? header)
    {
        const string scheme = "Bearer ";
        if (header is null || header.Length != scheme.Length + Length || !header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var token = header[scheme.Length..];
        return IsWellFormed(token) ? token : null;
    }
}
