namespace AdminKit;

/// <summary>
/// The result of one run of an action for one target. The runner audits <see cref="Succeeded"/> as
/// <see cref="AdminAuditOutcome.Succeeded"/> and a failure as <see cref="AdminAuditOutcome.Failed"/>.
/// </summary>
public sealed class AdminActionResult
{
    private AdminActionResult(bool succeeded, string? message, object? after, string? auditReason = null)
    {
        Succeeded = succeeded;
        Message = message;
        After = after;
        AuditReason = auditReason;
    }

    /// <summary>True when the action did what it was asked to do.</summary>
    public bool Succeeded { get; }

    /// <summary>
    /// A key of the module strings or a plain text, shown to the admin; or null. The message of a
    /// failure is also the reason of the failed audit entry.
    /// </summary>
    public string? Message { get; }

    /// <summary>The state after the call, or null. It goes to the result audit entry, serialized as JSON and redacted.</summary>
    public object? After { get; }

    /// <summary>
    /// The reason of the failed audit entry when it is not <see cref="Message"/>: the built-in user
    /// actions audit an error code and show the store message, which is never audited.
    /// </summary>
    internal string? AuditReason { get; }

    /// <summary>The action did what it was asked to do.</summary>
    /// <param name="after">The state after the call, or null.</param>
    /// <param name="message">A message for the admin, or null for the general success text.</param>
    /// <returns>The result.</returns>
    public static AdminActionResult Success(object? after = null, string? message = null) => new(true, message, after);

    /// <summary>The action did not do it, for example because the user is already blocked.</summary>
    /// <param name="message">The message for the admin; also the reason of the failed audit entry.</param>
    /// <param name="after">The state after the call, or null.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentException"><paramref name="message"/> is null, empty or white space.</exception>
    public static AdminActionResult Failure(string message, object? after = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new(false, message, after);
    }

    /// <summary>A failure whose audit reason is not the message (built-in actions only).</summary>
    /// <param name="message">The message for the admin; not audited.</param>
    /// <param name="auditReason">The reason of the failed audit entry.</param>
    /// <returns>The result.</returns>
    internal static AdminActionResult FailureForAudit(string message, string auditReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(auditReason);
        return new(false, message, null, auditReason);
    }
}
