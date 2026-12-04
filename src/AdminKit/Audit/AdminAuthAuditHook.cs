using System.Diagnostics;
using AdminKit.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Audit;

/// <summary>
/// Writes the audit entries of the sign-in, account and command-line code to
/// <c>admin.audit_entries</c>, in the caller's unit of work. The actor is the one of the entry
/// (a sign-in step or a command has an actor that is not the scope actor). The IP address and the
/// correlation ID come from the <see cref="IAdminContext"/> of the current request; a command has
/// no request, so its IP is null.
/// </summary>
internal sealed class AdminAuthAuditHook(AdminAuditWriter writer, IHttpContextAccessor accessor) : IAdminAuthAuditHook
{
    public async Task WriteAsync(AdminAuthAuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var context = accessor.HttpContext?.RequestServices.GetService<IAdminContext>();
        var correlationId = context?.CorrelationId ?? Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        var auditEntry = new AdminAuditEntry(entry.Action, entry.TargetType, entry.TargetId, Reason: entry.Reason)
        {
            Outcome = OutcomeOf(entry.Outcome),
        };
        await writer.WriteAsync(entry.Actor, auditEntry, context?.RemoteIp, correlationId, cancellationToken).ConfigureAwait(false);
    }

    internal static AdminAuditOutcome OutcomeOf(string outcome) => outcome switch
    {
        AdminAuthAuditEntry.Succeeded => AdminAuditOutcome.Succeeded,
        AdminAuthAuditEntry.Failed => AdminAuditOutcome.Failed,
        _ => throw new ArgumentException($"The auth audit outcome '{outcome}' is not known.", nameof(outcome)),
    };
}
