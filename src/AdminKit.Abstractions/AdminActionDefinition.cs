namespace AdminKit;

/// <summary>
/// An action on a target: a call to host code (or an external system) with an optional reason as
/// its only input. Register it with <see cref="IAdminModuleBuilder.AddAction{TTarget}"/>. The
/// action runner checks the permission against the database for every target, writes an
/// <see cref="AdminAuditOutcome.Attempted"/> audit entry, runs <see cref="RunAsync"/> outside the
/// AdminKit transaction, and writes <see cref="AdminAuditOutcome.Succeeded"/> or
/// <see cref="AdminAuditOutcome.Failed"/> from its result. An action that needs another input is a
/// dialog of the module that calls a checked service, not an action.
/// </summary>
/// <typeparam name="TTarget">The target type: <see cref="AdminUserRef"/> (an app user) or <see cref="AdminEntityRef"/> (a row of a host entity).</typeparam>
public sealed class AdminActionDefinition<TTarget>
    where TTarget : notnull
{
    /// <summary>
    /// <c>&lt;module id&gt;.[&lt;scope&gt;.]&lt;verb&gt;</c>: two to four lower-case segments, at most
    /// 100 characters, the first segment the module ID, unique. It is also the audit action name, so
    /// a rename is a breaking change of the module.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>The button text: a key of the module strings or a plain text.</summary>
    public required string Title { get; init; }

    /// <summary>A registered permission (of any module). The runner checks it for every target.</summary>
    public required string Permission { get; init; }

    /// <summary>
    /// The call. It gets the context of one target and the cancellation token of the run. It must not
    /// capture scoped services: it resolves them from <see cref="AdminActionContext{TTarget}.Services"/>.
    /// A returned <see cref="AdminActionResult.Failure"/> is audited as failed; an exception is
    /// audited as failed, logged, and the admin sees a general error text.
    /// </summary>
    public required Func<AdminActionContext<TTarget>, CancellationToken, Task<AdminActionResult>> RunAsync { get; init; }

    /// <summary>Where the action shows and runs. The default is <see cref="AdminActionScope.Row"/>.</summary>
    public AdminActionScope Scope { get; init; } = AdminActionScope.Row;

    /// <summary>True to ask the admin to confirm before the run. A UI step only; it is not a control.</summary>
    public bool RequiresConfirmation { get; init; }

    /// <summary>True when the admin must type a reason (1 to 1,000 characters after trimming). It goes to the audit entries.</summary>
    public bool RequiresReason { get; init; }

    /// <summary>
    /// For <see cref="AdminUserRef"/> targets: the user type key (<c>^[a-z][a-z0-9_]*$</c>) that the
    /// action applies to, or null for every user type. The runner refuses a target of another type.
    /// </summary>
    public string? UserType { get; init; }

    /// <summary>
    /// For <see cref="AdminEntityRef"/> targets: the key of the registered entity that the action
    /// applies to. Required for an action on entity rows; null for an action on app users. The
    /// runner refuses a target of another entity, and runs the action only for a row that the
    /// entity finds (through the host query filters, its base scope and not soft-deleted).
    /// </summary>
    public string? EntityKey { get; init; }

    /// <summary>
    /// True for a built-in entity action whose call checks the row and writes the audit entries
    /// itself (delete, restore); the runner then only checks the permission, the scope, the target
    /// and the reason.
    /// </summary>
    internal bool ChecksItself { get; init; }

    /// <summary>True for an action that shows on the deleted rows of a soft-deleted entity (restore); the other entity actions show on the rows that are not deleted.</summary>
    internal bool OnDeletedRows { get; init; }

    /// <summary>The position of the action; lower first.</summary>
    public int Order { get; init; }
}
