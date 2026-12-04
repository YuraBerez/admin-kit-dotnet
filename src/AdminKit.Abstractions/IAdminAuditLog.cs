namespace AdminKit;

/// <summary>
/// Writes audit entries to the AdminKit audit log. The actor, the IP address and the correlation
/// ID come from <see cref="IAdminContext"/>; the time comes from the database clock.
/// </summary>
public interface IAdminAuditLog
{
    /// <summary>
    /// Adds the entry to the current <see cref="IAdminUnitOfWork"/>. The entry commits or rolls
    /// back with the change. The values of <see cref="AdminAuditEntry.Before"/> and
    /// <see cref="AdminAuditEntry.After"/> are redacted before they are stored.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the entry is in the transaction.</returns>
    /// <exception cref="InvalidOperationException">No unit of work is active.</exception>
    /// <exception cref="ArgumentException">
    /// The action name is not valid, a value is too long, or the outcome is
    /// <see cref="AdminAuditOutcome.Attempted"/>.
    /// </exception>
    Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default);
}
