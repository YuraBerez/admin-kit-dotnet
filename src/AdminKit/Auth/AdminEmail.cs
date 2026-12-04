using System.Net.Mail;

namespace AdminKit.Auth;

/// <summary>Rules for an admin email address.</summary>
internal static class AdminEmail
{
    public const int MaxLength = 254;

    /// <summary>The value of <c>normalized_email</c>: trimmed and in upper case (invariant).</summary>
    public static string Normalize(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return email.Trim().ToUpperInvariant();
    }

    /// <summary>True when <paramref name="email"/> (trimmed) is one plain address, such as <c>owner@example.com</c>.</summary>
    public static bool IsValid(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var trimmed = email.Trim();
        return trimmed.Length <= MaxLength
            && MailAddress.TryCreate(trimmed, out var address)
            && address.Address == trimmed
            && string.IsNullOrEmpty(address.DisplayName);
    }
}
