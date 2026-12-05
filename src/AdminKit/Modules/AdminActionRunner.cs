using Microsoft.Extensions.Logging;

namespace AdminKit.Modules;

/// <summary>The outcome of an action for one target.</summary>
internal enum AdminActionStatus
{
    /// <summary>The action returned a success.</summary>
    Succeeded,

    /// <summary>The action returned a failure; <see cref="AdminActionRun.Message"/> is its module text.</summary>
    Failed,

    /// <summary>The action threw. It is audited as failed and logged; the admin sees a general text.</summary>
    Error,

    /// <summary>The runner refused the run before the permission check; nothing is written.</summary>
    Refused,

    /// <summary>The permission check failed; nothing runs and nothing is written.</summary>
    Forbidden,
}

/// <summary>Why the runner refused a run. The action bar shows a text per value.</summary>
internal enum AdminActionRefusal
{
    None,
    UnknownAction,
    Scope,
    Target,
    Reason,
    BulkLimit,
}

/// <summary>The outcome of an action for one target.</summary>
internal sealed record AdminActionRun(
    AdminUserRef? Target,
    AdminActionStatus Status,
    AdminActionRefusal Refusal = AdminActionRefusal.None,
    string? Message = null,
    AdminForbiddenReason? Forbidden = null)
{
    public static AdminActionRun Refused(AdminUserRef? target, AdminActionRefusal refusal) => new(target, AdminActionStatus.Refused, refusal);
}

/// <summary>
/// The outcome of a bulk run: the run of each target in order, or the refusal of the whole run
/// (<see cref="Refusal"/>, no target ran). <see cref="NotRun"/> counts the targets after a cancel.
/// </summary>
internal sealed record AdminActionBulkRun(IReadOnlyList<AdminActionRun> Runs, AdminActionRefusal Refusal = AdminActionRefusal.None, int NotRun = 0)
{
    public int Count(AdminActionStatus status) => Runs.Count(r => r.Status == status);

    /// <summary>The reason of the first denied target, or null.</summary>
    public AdminForbiddenReason? Forbidden => Runs.FirstOrDefault(r => r.Forbidden is not null)?.Forbidden;
}

/// <summary>
/// Runs module actions (docs/plans/modules.md, section 5). It never trusts what the action bar
/// showed: for every run it finds the action in the catalog, checks the scope, the target, the
/// reason, and the permission in a unit of work (the database path, not the cache), then runs the
/// action outside the AdminKit transaction through the result-aware
/// <see cref="IAdminAuditLog.WriteAroundAsync{T}(AdminAuditEntry, Func{CancellationToken, Task{T}}, Func{T, AdminAuditResult}, CancellationToken)"/>.
/// A bulk run refuses more than <see cref="MaxBulkTargets"/> targets before any run, then runs
/// each target with its own check and its own audit entries; a failed or refused target does not
/// stop the others, a cancel stops after the current target (the targets after it are not run
/// and not audited). The same target twice in a selection runs once. Scoped (the circuit or the request).
/// </summary>
internal sealed partial class AdminActionRunner(
    AdminModuleCatalog catalog,
    IAdminAuthorization authorization,
    IAdminUnitOfWork unitOfWork,
    IAdminAuditLog audit,
    IAdminContext context,
    IServiceProvider services,
    ILogger<AdminActionRunner> logger)
{
    /// <summary>The largest selection of one bulk run (Q4). A larger one is refused, never cut.</summary>
    public const int MaxBulkTargets = 100;

    /// <summary>The longest reason: the limit of the audit reason. A longer one is refused, never cut.</summary>
    public const int MaxReasonLength = 1000;

    /// <summary>The audit limits of the target type and the target ID.</summary>
    private const int MaxUserTypeLength = 100;
    private const int MaxUserIdLength = 200;

    /// <summary>Runs the action for one target (a row or a detail page). The action needs <see cref="AdminActionScope.Row"/>.</summary>
    public Task<AdminActionRun> RunAsync(string actionId, AdminUserRef target, string? reason, CancellationToken cancellationToken = default)
    {
        var action = catalog.FindAction(actionId);
        if (action is null)
        {
            return Task.FromResult(AdminActionRun.Refused(target, AdminActionRefusal.UnknownAction));
        }

        if (!action.Action.Scope.HasFlag(AdminActionScope.Row))
        {
            return Task.FromResult(AdminActionRun.Refused(target, AdminActionRefusal.Scope));
        }

        if (!TryReason(action, reason, out var trimmed))
        {
            return Task.FromResult(AdminActionRun.Refused(target, AdminActionRefusal.Reason));
        }

        return RunOneAsync(action, target, trimmed, cancellationToken);
    }

    /// <summary>Runs the action for a selection. The action needs <see cref="AdminActionScope.Bulk"/>.</summary>
    public async Task<AdminActionBulkRun> RunBulkAsync(string actionId, IReadOnlyList<AdminUserRef> targets, string? reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var action = catalog.FindAction(actionId);
        if (action is null)
        {
            return new AdminActionBulkRun([], AdminActionRefusal.UnknownAction);
        }

        if (targets.Count > MaxBulkTargets)
        {
            return new AdminActionBulkRun([], AdminActionRefusal.BulkLimit);
        }

        if (!action.Action.Scope.HasFlag(AdminActionScope.Bulk))
        {
            return new AdminActionBulkRun([], AdminActionRefusal.Scope);
        }

        if (!TryReason(action, reason, out var trimmed))
        {
            return new AdminActionBulkRun([], AdminActionRefusal.Reason);
        }

        // A copy: the caller's list (the selection of the page) can change while the run goes on.
        // The same user twice runs once.
        var selection = targets.Distinct().ToList();
        var runs = new List<AdminActionRun>(selection.Count);
        foreach (var target in selection)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                runs.Add(await RunOneAsync(action, target, trimmed, cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The current target is audited as failed by WriteAroundAsync (or did not start).
                runs.Add(new AdminActionRun(target, AdminActionStatus.Error));
                break;
            }
        }

        return new AdminActionBulkRun(runs, NotRun: selection.Count - runs.Count);
    }

    private async Task<AdminActionRun> RunOneAsync(AdminActionEntry action, AdminUserRef? target, string? reason, CancellationToken cancellationToken)
    {
        var definition = action.Definition;
        if (target is null
            || string.IsNullOrEmpty(target.UserType) || target.UserType.Length > MaxUserTypeLength
            || string.IsNullOrEmpty(target.UserId) || target.UserId.Length > MaxUserIdLength
            || (definition.UserType is not null && !string.Equals(definition.UserType, target.UserType, StringComparison.Ordinal)))
        {
            return AdminActionRun.Refused(target, AdminActionRefusal.Target);
        }

        try
        {
            // The control: a short unit, so the check reads the database and not the cache. A
            // revoke between the render (or the previous target) and this run denies it.
            await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await authorization.EnsurePermissionAsync(definition.Permission, ct).ConfigureAwait(false);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);

            var actionContext = new AdminActionContext<AdminUserRef>(target, reason, context.Actor, services);
            var result = await audit.WriteAroundAsync(
                new AdminAuditEntry(definition.Id, target.UserType, target.UserId, Reason: reason),
                async ct => await definition.RunAsync(actionContext, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"The action '{definition.Id}' returned null. Return AdminActionResult.Success or Failure."),
                r => r.Succeeded ? AdminAuditResult.Succeeded(r.After) : AdminAuditResult.Failed(r.AuditReason ?? r.Message, r.After),
                cancellationToken).ConfigureAwait(false);

            return new AdminActionRun(target, result.Succeeded ? AdminActionStatus.Succeeded : AdminActionStatus.Failed, Message: result.Message);
        }
        catch (AdminForbiddenException ex)
        {
            // A denial, not a crash: the check already logged it. From the check nothing ran and
            // nothing was written; from a checked service inside the action, the audit has "failed".
            LogDenied(logger, definition.Id, action.Module.Id, ex.Permission, ex.Reason);
            return new AdminActionRun(target, AdminActionStatus.Forbidden, Forbidden: ex.Reason);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, definition.Id, action.Module.Id, ex);
            return new AdminActionRun(target, AdminActionStatus.Error);
        }
    }

    private static bool TryReason(AdminActionEntry action, string? reason, out string? trimmed)
    {
        trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        return trimmed is null ? !action.Definition.RequiresReason : trimmed.Length <= MaxReasonLength;
    }

    [LoggerMessage(EventId = 120, Level = LogLevel.Error, Message = "The action '{ActionId}' of the module '{ModuleId}' threw an exception. It is audited as failed; the admin sees a general error text.")]
    private static partial void LogFailed(ILogger logger, string actionId, string moduleId, Exception exception);

    [LoggerMessage(EventId = 121, Level = LogLevel.Debug, Message = "The action '{ActionId}' of the module '{ModuleId}' was denied the permission '{Permission}': {Reason}.")]
    private static partial void LogDenied(ILogger logger, string actionId, string moduleId, string permission, AdminForbiddenReason reason);
}
