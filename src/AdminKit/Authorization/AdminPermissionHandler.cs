using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Authorization;

/// <summary>
/// Handles the requirement of <see cref="AdminPermissionAttribute"/> for endpoint authorization
/// (the first request of a page, admin endpoints) with the evaluator. The multi-factor state comes
/// from the principal's <c>amr</c> claim.
/// </summary>
internal sealed class AdminPermissionHandler(AdminPermissionEvaluator evaluator) : AuthorizationHandler<AdminPermissionRequirement>
{
    /// <summary>Set on the request when the check failed for MFA, so the access-denied redirect can say it.</summary>
    public static readonly object MfaRequiredKey = new();

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminPermissionRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);
        var http = context.Resource as HttpContext;
        var reason = await evaluator.CheckAsync(
            context.User,
            AdminSessionClaims.IsMfa(context.User),
            requirement.Permission,
            http?.RequestAborted ?? CancellationToken.None).ConfigureAwait(false);

        if (reason is null)
        {
            context.Succeed(requirement);
        }
        else if (reason == AdminForbiddenReason.MfaRequired && http is not null)
        {
            http.Items[MfaRequiredKey] = true;
        }
    }
}
