using System.Text;
using AdminKit.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace AdminKit.Auth;

/// <summary>Hashes and checks admin passwords. An interface, so tests can count the checks.</summary>
internal interface IAdminPasswordHasher
{
    string Hash(string password);

    /// <summary>
    /// Checks <paramref name="password"/> against <paramref name="hash"/>. With a null hash it
    /// checks against a fixed dummy hash and fails, so a failure takes the same time for an unknown
    /// email, a locked or an inactive account.
    /// </summary>
    PasswordVerificationResult Verify(string? hash, string password);
}

/// <summary>
/// The Identity <see cref="PasswordHasher{TUser}"/> with own options (PBKDF2-HMAC-SHA512, format
/// V3, 210,000 iterations). The host's global <c>PasswordHasherOptions</c> are not used.
/// </summary>
internal sealed class AdminPasswordHasher : IAdminPasswordHasher
{
    /// <summary>The OWASP Password Storage Cheat Sheet value for PBKDF2-HMAC-SHA512.</summary>
    public const int IterationCount = 210_000;

    private readonly PasswordHasher<AdminAccount> _hasher = new(Options.Create(new PasswordHasherOptions
    {
        CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
        IterationCount = IterationCount,
    }));

    private readonly Lazy<string> _dummyHash;

    public AdminPasswordHasher()
    {
        _dummyHash = new Lazy<string>(() => Hash(AdminSecrets.CreateSecurityStamp()), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Unicode text is NFC-normalized, so the same password typed on another system matches.</summary>
    public static string Normalize(string password) => password.Normalize(NormalizationForm.FormC);

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return _hasher.HashPassword(null!, Normalize(password));
    }

    public PasswordVerificationResult Verify(string? hash, string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (hash is null)
        {
            _ = _hasher.VerifyHashedPassword(null!, _dummyHash.Value, Normalize(password));
            return PasswordVerificationResult.Failed;
        }

        return _hasher.VerifyHashedPassword(null!, hash, Normalize(password));
    }
}
