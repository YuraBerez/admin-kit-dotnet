using System.Security.Claims;

namespace AdminKit.Authorization;

/// <summary>Reads the admin from a principal of the <c>AdminKit</c> scheme.</summary>
internal static class AdminSessionClaims
{
    /// <summary>The claim type of the authentication methods; #4 adds one claim per value.</summary>
    public const string AuthenticationMethod = "amr";

    public const string Mfa = "mfa";

    /// <summary>The <c>AdminKit</c> identity of the principal, or null (for example a host JWT principal).</summary>
    public static ClaimsIdentity? AdminIdentity(ClaimsPrincipal? user) =>
        user?.Identities.FirstOrDefault(i => i.IsAuthenticated
            && string.Equals(i.AuthenticationType, AdminKitSchemeName.Value, StringComparison.Ordinal)
            && i.FindFirst(ClaimTypes.NameIdentifier) is { Value.Length: > 0 });

    /// <summary>True when the <c>AdminKit</c> identity has <c>amr</c> = <c>mfa</c>.</summary>
    public static bool IsMfa(ClaimsPrincipal? user) =>
        AdminIdentity(user)?.HasClaim(AuthenticationMethod, Mfa) == true;
}
