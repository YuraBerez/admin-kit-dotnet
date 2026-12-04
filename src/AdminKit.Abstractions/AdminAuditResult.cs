namespace AdminKit;

/// <summary>
/// The result entry of a call that <see cref="IAdminAuditLog.WriteAroundAsync{T}(AdminAuditEntry, Func{CancellationToken, Task{T}}, Func{T, AdminAuditResult}, CancellationToken)"/>
/// audits: the outcome that the returned value means, and the state after the call.
/// </summary>
public sealed class AdminAuditResult
{
    private AdminAuditResult(AdminAuditOutcome outcome, object? after, string? reason)
    {
        Outcome = outcome;
        After = after;
        Reason = reason;
    }

    /// <summary><see cref="AdminAuditOutcome.Succeeded"/> or <see cref="AdminAuditOutcome.Failed"/>.</summary>
    public AdminAuditOutcome Outcome { get; }

    /// <summary>The state after the call, taken from the returned value, or null. It is serialized as JSON and redacted.</summary>
    public object? After { get; }

    /// <summary>A short message or code, or null to keep the reason of the entry. Text longer than 1,000 characters is cut.</summary>
    public string? Reason { get; }

    /// <summary>The call did what it was asked to do.</summary>
    /// <param name="after">The state after the call, or null.</param>
    /// <param name="reason">A message, or null to keep the reason of the entry.</param>
    /// <returns>The result.</returns>
    public static AdminAuditResult Succeeded(object? after = null, string? reason = null) => new(AdminAuditOutcome.Succeeded, after, reason);

    /// <summary>The call returned a failure, for example a refused refund.</summary>
    /// <param name="reason">The failure message or code, or null to keep the reason of the entry.</param>
    /// <param name="after">The state after the call, or null.</param>
    /// <returns>The result.</returns>
    public static AdminAuditResult Failed(string? reason = null, object? after = null) => new(AdminAuditOutcome.Failed, after, reason);
}
