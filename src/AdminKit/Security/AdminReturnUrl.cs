using Microsoft.AspNetCore.Http;

namespace AdminKit.Security;

/// <summary>
/// The return URL rule: a redirect after sign-in never leaves the admin path. Only a relative path
/// under the admin path base is kept; every other value gives the dashboard.
/// </summary>
internal static class AdminReturnUrl
{
    /// <summary>
    /// Returns <paramref name="value"/> when it is a local path that starts with
    /// <c>{adminBase}/</c> (or equals <paramref name="adminBase"/>), and has no <c>//</c>, no
    /// <c>\</c>, no control character and no <c>.</c> or <c>..</c> segment after one percent-decode.
    /// Else the dashboard, <c>{adminBase}/</c>.
    /// </summary>
    public static string Resolve(string? value, PathString adminBase)
    {
        var dashboard = adminBase.Value + "/";
        if (string.IsNullOrEmpty(value) || !IsLocalAdminPath(value, adminBase.Value ?? string.Empty))
        {
            return dashboard;
        }

        return value;
    }

    private static bool IsLocalAdminPath(string value, string adminBase)
    {
        if (!value.StartsWith(adminBase + "/", StringComparison.OrdinalIgnoreCase)
            && !value.Equals(adminBase, StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith(adminBase + "?", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return false;
        }

        foreach (var text in (ReadOnlySpan<string>)[value, decoded])
        {
            if (text.Contains("//", StringComparison.Ordinal) || text.Contains('\\', StringComparison.Ordinal) || text.Any(char.IsControl))
            {
                return false;
            }
        }

        var path = decoded.Split('?', '#')[0];
        return !path.Split('/').Any(segment => segment is "." or "..");
    }
}
