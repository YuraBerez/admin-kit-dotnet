namespace AdminKit;

/// <summary>One audit entry, as a module or a host library gives it to <see cref="IAdminAuditLog"/>.</summary>
/// <param name="Action">
/// The action: two to four lower-case segments joined by dots, for example <c>orders.refund</c>
/// or <c>admins.invite.create</c>. At most 100 characters. The first segment is the module.
/// </param>
/// <param name="TargetType">The kind of the changed object, for example <c>order</c>. At most 100 characters.</param>
/// <param name="TargetId">The ID of the changed object, or null for an entry about a set. At most 200 characters.</param>
/// <param name="Before">The state before the change, or null. It is serialized as JSON and redacted.</param>
/// <param name="After">The state after the change, or null. It is serialized as JSON and redacted.</param>
/// <param name="Reason">The reason that the admin typed, or a short code. Text longer than 1,000 characters is cut.</param>
public sealed record AdminAuditEntry(
    string Action,
    string TargetType,
    string? TargetId,
    object? Before = null,
    object? After = null,
    string? Reason = null)
{
    /// <summary>The outcome of the action. The default is <see cref="AdminAuditOutcome.Succeeded"/>.</summary>
    public AdminAuditOutcome Outcome { get; init; } = AdminAuditOutcome.Succeeded;
}
