using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Auth;

/// <summary>
/// One audit entry of the account and sign-in code. It never holds a secret: no password, hash,
/// TOTP code or secret, recovery code or token (a token entry has the token row ID only).
/// </summary>
/// <param name="Action">For example <c>auth.sign_in</c> or <c>admins.unlock</c>.</param>
/// <param name="Outcome"><c>succeeded</c> or <c>failed</c>.</param>
/// <param name="Actor">Who did it: an admin, <c>system:cli</c> or anonymous.</param>
/// <param name="TargetType"><c>admin</c>, <c>token</c> or <c>invitation</c>.</param>
/// <param name="TargetId">The ID of the target row.</param>
/// <param name="Reason">A short reason or detail, such as <c>password</c>, <c>replay</c> or <c>source=cli</c>.</param>
internal sealed record AdminAuthAuditEntry(string Action, string Outcome, AdminActor Actor, string TargetType, string TargetId, string? Reason = null)
{
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}

/// <summary>
/// Writes audit entries in the caller's unit of work. <c>AdminAuthAuditHook</c> writes them to
/// <c>admin.audit_entries</c>; tests replace it with a recording hook.
/// </summary>
internal interface IAdminAuthAuditHook
{
    Task WriteAsync(AdminAuthAuditEntry entry, CancellationToken cancellationToken);
}

/// <summary>The audit actor of an admin, with the display name of the admin row.</summary>
internal static class AdminAuditActors
{
    /// <summary>The admin as the actor; the ID is the name when the row is gone.</summary>
    public static async Task<AdminActor> AdminAsync(AdminKitDbContext context, Guid adminId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var name = await context.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => a.DisplayName)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var id = adminId.ToString();
        return new AdminActor(id, name ?? id, AdminActorKind.Admin);
    }
}
