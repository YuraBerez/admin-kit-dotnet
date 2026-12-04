using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace AdminKit.Auth;

/// <summary>Encrypts TOTP secrets at rest with Data Protection (purpose <c>AdminKit.TotpSecret.v1</c>).</summary>
internal sealed class AdminTotpSecretProtector(IDataProtectionProvider provider)
{
    public const string Purpose = "AdminKit.TotpSecret.v1";

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public byte[] Protect(byte[] secret) => _protector.Protect(secret);

    /// <summary>The secret, or null when it cannot be decrypted (for example the key is lost).</summary>
    public byte[]? TryUnprotect(byte[] protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
