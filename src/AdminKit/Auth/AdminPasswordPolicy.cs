using System.Globalization;
using System.Reflection;
using System.Text;

namespace AdminKit.Auth;

/// <summary>
/// The password rules (NIST SP 800-63B style): a minimum length, at most 128 characters, no
/// composition rules, not the email or the display name, not a common password.
/// </summary>
internal static class AdminPasswordPolicy
{
    public const int MaxLength = 128;

    private static readonly Lazy<HashSet<string>> CommonPasswords = new(LoadCommonPasswords, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Returns an error message for the user, or null when the password is allowed.</summary>
    public static string? Validate(string? password, int minLength, string? email, string? displayName)
    {
        if (string.IsNullOrEmpty(password))
        {
            return "The password is empty.";
        }

        // The length is in text elements (what a user sees as one character), after NFC.
        var normalized = AdminPasswordHasher.Normalize(password);
        var length = new StringInfo(normalized).LengthInTextElements;
        if (length < minLength)
        {
            return $"The password must have at least {minLength} characters.";
        }

        if (length > MaxLength)
        {
            return $"The password must have at most {MaxLength} characters.";
        }

        if (Same(normalized, email) || Same(normalized, displayName))
        {
            return "The password must not be the email or the display name.";
        }

        if (CommonPasswords.Value.Contains(normalized))
        {
            return "This password is too common. Use a longer phrase that is not easy to guess.";
        }

        return null;
    }

    private static bool Same(string password, string? value) =>
        !string.IsNullOrWhiteSpace(value) && string.Equals(password.Trim(), value.Trim().Normalize(NormalizationForm.FormC), StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> LoadCommonPasswords()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AdminKit.Auth.CommonPasswords.txt")
            ?? throw new InvalidOperationException("The common password list is not in the assembly.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && line[0] != '#')
            {
                set.Add(line);
            }
        }

        return set;
    }
}
