using System.Globalization;
using System.Security.Claims;
using AdminKit.Authorization;
using Microsoft.AspNetCore.Authentication;

namespace AdminKit.Security;

/// <summary>
/// The claims of the <c>AdminKit</c> cookie: <see cref="ClaimTypes.NameIdentifier"/> (admin ID),
/// <see cref="ClaimTypes.Name"/>, <see cref="ClaimTypes.Email"/>, the security stamp, the sign-in
/// time and the session ID and one <c>amr</c> claim per method. No permission or role claims.
/// </summary>
internal static class AdminClaims
{
    /// <summary>The security stamp at sign-in.</summary>
    public const string Stamp = "adminkit:stamp";

    /// <summary>The sign-in time (Unix seconds). Copied unchanged on every renewal: the absolute limit counts from it.</summary>
    public const string AuthTime = "adminkit:auth_time";

    /// <summary>The ID of the stored session (<c>admin.admin_sessions</c>); copied unchanged on every renewal.</summary>
    public const string SessionId = "adminkit:sid";

    /// <summary>The ID of the MCP token of a token principal (ADR-0024). Only a token principal carries it.</summary>
    public const string TokenId = "adminkit:tid";

    /// <summary>The channel of the call (<c>mcp</c> for an MCP token principal). Absent for a UI session.</summary>
    public const string Via = "adminkit:via";

    /// <summary>Authentication methods (RFC 8176): one claim per value.</summary>
    public const string Amr = AdminSessionClaims.AuthenticationMethod;

    public const string Password = "pwd";

    public const string Mfa = AdminSessionClaims.Mfa;

    /// <summary>The ticket property with the time of the last security stamp check (Unix seconds).</summary>
    public const string CheckedProperty = "adminkit:checked";

    public static ClaimsPrincipal Create(Guid adminId, string displayName, string email, string stamp, DateTimeOffset authTime, bool mfa, Guid sessionId)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, adminId.ToString()),
            new(ClaimTypes.Name, displayName),
            new(ClaimTypes.Email, email),
            new(Stamp, stamp),
            new(AuthTime, authTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new(Amr, Password),
            new(SessionId, sessionId.ToString()),
        ];
        if (mfa)
        {
            claims.Add(new Claim(Amr, Mfa));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme));
    }

    /// <summary>True when the <c>AdminKit</c> identity of <paramref name="user"/> has <c>amr</c> = <c>mfa</c>.</summary>
    public static bool IsMfa(ClaimsPrincipal user) => AdminSessionClaims.IsMfa(user);

    public static DateTimeOffset? GetAuthTime(ClaimsPrincipal user) =>
        long.TryParse(user.FindFirstValue(AuthTime), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    public static Guid? GetSessionId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(SessionId), out var id) ? id : null;

    public static Guid? GetAdminId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public static DateTimeOffset? GetChecked(AuthenticationProperties? properties) =>
        properties?.GetString(CheckedProperty) is { } value
            && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    public static void SetChecked(AuthenticationProperties properties, DateTimeOffset time) =>
        properties.SetString(CheckedProperty, time.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
}
