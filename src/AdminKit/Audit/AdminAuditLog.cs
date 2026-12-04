namespace AdminKit.Audit;

/// <summary>The <see cref="IAdminAuditLog"/> of a scope: the actor, IP and correlation ID come from <see cref="IAdminContext"/>.</summary>
internal sealed class AdminAuditLog(IAdminContext context, AdminAuditWriter writer) : IAdminAuditLog
{
    public Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Outcome == AdminAuditOutcome.Attempted)
        {
            // Only the helper that also writes the result writes an attempted entry; an attempt
            // without a result would show as unknown forever.
            throw new ArgumentException("WriteAsync does not write an attempted entry. Use Succeeded or Failed.", nameof(entry));
        }

        return writer.WriteAsync(context.Actor, entry, context.RemoteIp, context.CorrelationId, cancellationToken);
    }
}
