using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using AdminKit.Audit;
using AdminKit.Authorization;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Security;

/// <summary>
/// The <see cref="IAdminContext"/> of a request or a circuit. The branch captures the request; the
/// circuit handler captures the hub request at circuit start. It never reads the current
/// <see cref="HttpContext"/> later.
/// </summary>
internal sealed class AdminContext(AdminAuthenticationState authentication) : IAdminContext, IAdminChannel
{
    public AdminActor Actor => ActorOf(authentication.User);

    /// <summary>True when the admin principal of the scope has the <c>amr</c> value <c>mfa</c>.</summary>
    public bool IsMfaSession => AdminClaims.IsMfa(authentication.User);

    /// <summary>
    /// The channel of the call: <c>adminkit:via</c> of the <c>AdminKit</c> identity, only when it is a
    /// known value and the same identity has the token ID claim <c>adminkit:tid</c> (a token principal,
    /// ADR-0024). Otherwise null (the UI): a claim that a claims transformation adds to a cookie
    /// principal does not count.
    /// </summary>
    public string? Via =>
        AdminSessionClaims.AdminIdentity(authentication.User) is { } identity
        && identity.FindFirst(AdminClaims.TokenId) is { Value.Length: > 0 }
        && identity.FindFirst(AdminClaims.Via) is { Value: var value }
        && AdminAuditValues.IsKnownVia(value)
            ? value
            : null;

    public IPAddress? RemoteIp { get; private set; }

    /// <summary>The admin principal of the scope.</summary>
    public ClaimsPrincipal User => authentication.User;

    public string CorrelationId { get; internal set; } = Guid.NewGuid().ToString("N");

    public void Capture(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        authentication.Set(context.User);
        RemoteIp = context.Connection.RemoteIpAddress;
        CorrelationId = Activity.Current is { } activity ? activity.TraceId.ToString() : context.TraceIdentifier;
    }

    /// <summary>
    /// Copies the principal, the remote IP and the correlation ID of another scope, for a child
    /// scope that runs a call for that scope (for example a user store call).
    /// </summary>
    public void CopyFrom(AdminContext other)
    {
        ArgumentNullException.ThrowIfNull(other);
        authentication.Set(other.User);
        RemoteIp = other.RemoteIp;
        CorrelationId = other.CorrelationId;
    }

    /// <summary>The actor of a principal: the admin with the display name of its session claims, or anonymous.</summary>
    internal static AdminActor ActorOf(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true || user.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } id)
        {
            return AdminActor.Anonymous;
        }

        return new AdminActor(id, user.FindFirstValue(ClaimTypes.Name) ?? id, AdminActorKind.Admin);
    }
}
