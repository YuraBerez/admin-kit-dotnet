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

    /// <summary>
    /// Audits a call outside the AdminKit transaction, for example to a host store. Commits an
    /// <see cref="AdminAuditOutcome.Attempted"/> entry in its own unit of work, runs the call, and
    /// commits a <see cref="AdminAuditOutcome.Succeeded"/> entry when the call returns, with the
    /// <c>attempt_id</c> of the attempted entry. The outcome of <paramref name="entry"/> is ignored.
    /// A call that throws or is canceled gets a <see cref="AdminAuditOutcome.Failed"/> entry with
    /// the exception type name as the reason, and the exception is thrown again. When the result
    /// entry cannot be written, the error is logged and the call result is returned.
    /// </summary>
    /// <remarks>
    /// Use the overload with a result mapper when the call can return a failure: this overload
    /// records every return as succeeded.
    /// </remarks>
    /// <typeparam name="T">The result type of the call.</typeparam>
    /// <param name="entry">The entry. Its <see cref="AdminAuditEntry.After"/> goes to both entries.</param>
    /// <param name="operation">The call. It gets <paramref name="cancellationToken"/>.</param>
    /// <param name="cancellationToken">Cancels the attempted entry and the call. The result entry is written also after a cancel.</param>
    /// <returns>The result of the call.</returns>
    /// <exception cref="InvalidOperationException">A unit of work is active: the attempted entry must commit before the call.</exception>
    /// <exception cref="ArgumentException">The action name is not valid or a value is too long. The call does not run.</exception>
    Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken);

    /// <summary>
    /// Audits a call outside the AdminKit transaction, and lets <paramref name="result"/> decide
    /// the outcome from the returned value. Commits an <see cref="AdminAuditOutcome.Attempted"/>
    /// entry in its own unit of work, runs the call, then commits the result entry with the
    /// <c>attempt_id</c> of the attempted entry: the outcome, the <c>after</c> state and the reason
    /// come from <paramref name="result"/>, which runs after the call (also the target ID, when
    /// <paramref name="entry"/> has none: <see cref="AdminAuditResult.TargetId"/>); <c>before</c> comes from
    /// <paramref name="entry"/>. A call that throws or is canceled gets a
    /// <see cref="AdminAuditOutcome.Failed"/> entry with the exception type name as the reason, and
    /// the exception is thrown again. A mapper that throws or returns null after the call returned
    /// does not change the result: the error is logged, no result entry is written (the outcome is
    /// unknown), and the call result is returned. When the result entry cannot be written, the
    /// error is logged and the call result is returned.
    /// </summary>
    /// <typeparam name="T">The result type of the call.</typeparam>
    /// <param name="entry">The entry. Its outcome is ignored; its <see cref="AdminAuditEntry.After"/> goes to the attempted entry only.</param>
    /// <param name="operation">The call. It gets <paramref name="cancellationToken"/>.</param>
    /// <param name="result">Maps the returned value to the result entry.</param>
    /// <param name="cancellationToken">Cancels the attempted entry and the call. The result entry is written also after a cancel.</param>
    /// <returns>The result of the call.</returns>
    /// <exception cref="InvalidOperationException">A unit of work is active: the attempted entry must commit before the call.</exception>
    /// <exception cref="ArgumentException">The action name is not valid or a value is too long. The call does not run.</exception>
    Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, Func<T, AdminAuditResult> result, CancellationToken cancellationToken = default);
}
