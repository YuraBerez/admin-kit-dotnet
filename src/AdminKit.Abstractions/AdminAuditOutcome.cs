namespace AdminKit;

/// <summary>The outcome of an audited action.</summary>
public enum AdminAuditOutcome
{
    /// <summary>The action completed.</summary>
    Succeeded = 0,

    /// <summary>The action failed.</summary>
    Failed = 1,

    /// <summary>
    /// The action started outside the AdminKit transaction, and its result is written in a second
    /// entry. <see cref="IAdminAuditLog.WriteAsync"/> does not accept this value.
    /// </summary>
    Attempted = 2,
}
