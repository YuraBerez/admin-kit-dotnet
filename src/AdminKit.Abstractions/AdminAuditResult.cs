namespace AdminKit;

/// <summary>
/// The result entry of a call that <see cref="IAdminAuditLog.WriteAroundAsync{T}(AdminAuditEntry, Func{CancellationToken, Task{T}}, Func{T, AdminAuditResult}, CancellationToken)"/>
/// audits: the outcome that the returned value means, and the state after the call.
/// </summary>
public sealed class AdminAuditResult
{
    private AdminAuditResult(AdminAuditOutcome outcome, object? after, string? reason, string? targetId = null)
    {
        Outcome = outcome;
        After = after;
        Reason = reason;
        TargetId = targetId;
    }

    /// <summary><see cref="AdminAuditOutcome.Succeeded"/> or <see cref="AdminAuditOutcome.Failed"/>.</summary>
    public AdminAuditOutcome Outcome { get; }

    /// <summary>The state after the call, taken from the returned value, or null. It is serialized as JSON and redacted.</summary>
    public object? After { get; }

    /// <summary>A short message or code, or null to keep the reason of the entry. Text longer than 1,000 characters is cut.</summary>
    public string? Reason { get; }

    /// <summary>
    /// The ID of the object that the call made (<see cref="Created"/>), or null. It is the target ID
    /// of the result entry when the entry has none.
    /// </summary>
    public string? TargetId { get; }

    /// <summary>The call did what it was asked to do.</summary>
    /// <param name="after">The state after the call, or null.</param>
    /// <param name="reason">A message, or null to keep the reason of the entry.</param>
    /// <returns>The result.</returns>
    public static AdminAuditResult Succeeded(object? after = null, string? reason = null) => new(AdminAuditOutcome.Succeeded, after, reason);

    /// <summary>
    /// The call made a new object, for example a row, and the attempted entry did not know its ID:
    /// the result entry gets <paramref name="targetId"/> as its target ID.
    /// </summary>
    /// <param name="targetId">The ID of the new object: 1 to 200 characters.</param>
    /// <param name="after">The state after the call, or null.</param>
    /// <param name="reason">A message, or null to keep the reason of the entry.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentException">The ID is empty.</exception>
    public static AdminAuditResult Created(string targetId, object? after = null, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        return new(AdminAuditOutcome.Succeeded, after, reason, targetId);
    }

    /// <summary>The call returned a failure, for example a refused refund.</summary>
    /// <param name="reason">The failure message or code, or null to keep the reason of the entry.</param>
    /// <param name="after">The state after the call, or null.</param>
    /// <returns>The result.</returns>
    public static AdminAuditResult Failed(string? reason = null, object? after = null) => new(AdminAuditOutcome.Failed, after, reason);
}
