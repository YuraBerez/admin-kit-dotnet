using AdminKit.Security;
using Microsoft.Extensions.Logging;

namespace AdminKit.Authorization;

/// <summary>
/// The <see cref="IAdminAuthorization"/> of a request or circuit. The principal comes from
/// <see cref="AdminAuthenticationState"/> (the source of <see cref="IAdminContext"/>), the
/// multi-factor state from <see cref="IAdminContext.IsMfaSession"/>. It never reads the current
/// HTTP context.
/// </summary>
internal sealed partial class AdminAuthorization(
    AdminAuthenticationState authentication,
    IAdminContext context,
    AdminPermissionEvaluator evaluator,
    ILogger<AdminAuthorization> logger) : IAdminAuthorization
{
    public async Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permission);
        return await evaluator.CheckAsync(authentication.User, context.IsMfaSession, permission, cancellationToken).ConfigureAwait(false) is null;
    }

    public async Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permission);
        if (await evaluator.CheckAsync(authentication.User, context.IsMfaSession, permission, cancellationToken).ConfigureAwait(false) is { } reason)
        {
            LogDenied(logger, context.Actor.Id, permission, reason);
            throw new AdminForbiddenException(permission, reason);
        }
    }

    /// <summary>
    /// Why the current admin may not use the permission, or null when it may. A page uses it to show
    /// a control also for <see cref="AdminForbiddenReason.MfaRequired"/>: the click then goes to step-up.
    /// </summary>
    public Task<AdminForbiddenReason?> CheckAsync(string permission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permission);
        return evaluator.CheckAsync(authentication.User, context.IsMfaSession, permission, cancellationToken);
    }

    /// <summary>Checks the access rule of a page for the current admin. Null when it may open.</summary>
    public Task<AdminForbiddenReason?> CheckPageAsync(Type page, CancellationToken cancellationToken = default) =>
        evaluator.CheckPageAsync(authentication.User, context.IsMfaSession, page, cancellationToken);

    /// <summary>Checks the access rule of a page with its route values (per-type pages need them).</summary>
    public Task<AdminPageDecision> CheckPageAsync(Type page, IReadOnlyDictionary<string, object?> routeValues, CancellationToken cancellationToken = default) =>
        evaluator.CheckPageAsync(authentication.User, context.IsMfaSession, page, routeValues, cancellationToken);

    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "AdminKit denied the permission '{Permission}' to the actor {Actor}: {Reason}.")]
    private static partial void LogDenied(ILogger logger, string actor, string permission, AdminForbiddenReason reason);
}
