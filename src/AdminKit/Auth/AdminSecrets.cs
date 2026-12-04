using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace AdminKit.Auth;

/// <summary>Random tokens, nonces, security stamps and recovery codes, and their hashes.</summary>
internal static class AdminSecrets
{
    /// <summary>The number of random bytes in a token, a nonce and a security stamp.</summary>
    public const int TokenBytes = 32;

    /// <summary>The number of codes in a recovery code set.</summary>
    public const int RecoveryCodeCount = 10;

    private const int RecoveryCodeLength = 16;

    /// <summary>A new token: 32 random bytes as base64url, and the SHA-256 of that text.</summary>
    public static (string Token, byte[] Hash) CreateToken()
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        return (token, HashToken(token));
    }

    /// <summary>The SHA-256 of a token, invitation or nonce text, as it is stored.</summary>
    public static byte[] HashToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return SHA256.HashData(Encoding.UTF8.GetBytes(token));
    }

    /// <summary>A new security stamp: 32 random bytes as base64url.</summary>
    public static string CreateSecurityStamp() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));

    /// <summary>A new recovery code: 16 Base32 characters (80 bits), shown as <c>XXXX-XXXX-XXXX-XXXX</c>.</summary>
    public static string CreateRecoveryCode()
    {
        var code = Base32.Encode(RandomNumberGenerator.GetBytes(RecoveryCodeLength * 5 / 8));
        return string.Join('-', code.Chunk(4).Select(c => new string(c)));
    }

    /// <summary>
    /// The code in upper case, without <c>-</c> and white space; null when the result is not 16
    /// Base32 characters.
    /// </summary>
    public static string? NormalizeRecoveryCode(string? code)
    {
        if (code is null)
        {
            return null;
        }

        var builder = new StringBuilder(RecoveryCodeLength);
        foreach (var c in code)
        {
            if (c == '-' || char.IsWhiteSpace(c))
            {
                continue;
            }

            var upper = char.ToUpperInvariant(c);
            if (!Base32.IsDigit(upper) || builder.Length == RecoveryCodeLength)
            {
                return null;
            }

            builder.Append(upper);
        }

        return builder.Length == RecoveryCodeLength ? builder.ToString() : null;
    }

    /// <summary>The SHA-256 of a normalized recovery code. 80 bits of entropy need no slow hash.</summary>
    public static byte[] HashRecoveryCode(string normalizedCode) => HashToken(normalizedCode);
}
