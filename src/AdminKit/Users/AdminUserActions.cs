using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Users;

/// <summary>
/// The built-in actions of a user type (docs/plans/users.md, section 7): <c>users.&lt;key&gt;.block</c>
/// and <c>.unblock</c> (row and bulk) with the capability Block, <c>users.&lt;key&gt;.reset_password</c>
/// (row only, Q11) with the capability ResetPassword. Each needs a confirmation and a reason. The
/// action runner checks the permission, the scope, the reason and the bulk limit, and audits each
/// target; <see cref="IAdminUserService"/> checks again and calls the store in a child scope with
/// the timeout of the type.
/// </summary>
internal static class AdminUserActions
{
    public const string Block = "block";
    public const string Unblock = "unblock";
    public const string ResetPassword = "reset_password";

    /// <summary>The definitions of the capabilities of the type, in their order.</summary>
    public static IReadOnlyList<AdminActionDefinition<AdminUserRef>> For(AdminUserType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var actions = new List<AdminActionDefinition<AdminUserRef>>();
        if (type.Has(AdminUserCapabilities.Block))
        {
            actions.Add(Define(type, Block, "UserActionBlock", AdminUserVerbs.Block, AdminActionScope.RowAndBulk, 10, (users, c, ct) => SetBlockedAsync(users, type, c, blocked: true, ct)));
            actions.Add(Define(type, Unblock, "UserActionUnblock", AdminUserVerbs.Block, AdminActionScope.RowAndBulk, 11, (users, c, ct) => SetBlockedAsync(users, type, c, blocked: false, ct)));
        }

        if (type.Has(AdminUserCapabilities.ResetPassword))
        {
            actions.Add(Define(type, ResetPassword, "UserActionResetPassword", AdminUserVerbs.ResetPassword, AdminActionScope.Row, 12, (users, c, ct) => ResetPasswordAsync(users, type, c, ct)));
        }

        return actions;
    }

    /// <summary>
    /// Maps a store result to the action result. A success has <paramref name="after"/> and the
    /// general text of the action (a store result has no success message). A failure shows the
    /// store message (in the strings of the type) or the general text of the error, and the audit
    /// gets only the error code (<see cref="AdminUserAudit.Result"/>): the store message is never audited.
    /// </summary>
    public static AdminActionResult Result(AdminUserType type, AdminUserResult result, object? after, string successKey, Func<string, string> storeText)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(storeText);
        if (result.Succeeded)
        {
            return AdminActionResult.Success(after, successKey);
        }

        var fallback = result.Error switch
        {
            AdminUserError.NotFound => "UserWriteNotFound",
            AdminUserError.Invalid => "UserWriteInvalid",
            AdminUserError.Conflict => "UserActionConflict",
            _ => "UserWriteRejected",
        };

        // NotFound has a fixed text: a store message could tell more about an ID of another type.
        var message = result.Error == AdminUserError.NotFound || string.IsNullOrWhiteSpace(result.Message) ? fallback : storeText(result.Message);
        return AdminActionResult.FailureForAudit(message, AdminUserAudit.Result(type, result, after).Reason!);
    }

    /// <summary>The <c>after</c> of a block or an unblock.</summary>
    public static Dictionary<string, object?> Blocked(bool blocked) => new(StringComparer.Ordinal) { ["blocked"] = blocked };

    private static AdminActionDefinition<AdminUserRef> Define(
        AdminUserType type,
        string verb,
        string title,
        string permissionVerb,
        AdminActionScope scope,
        int order,
        Func<IAdminUserService, AdminActionContext<AdminUserRef>, CancellationToken, Task<AdminActionResult>> run) => new()
        {
            Id = type.Permission(verb),
            Title = title,
            Permission = type.Permission(permissionVerb),
            Scope = scope,
            RequiresConfirmation = true,
            RequiresReason = true,
            UserType = type.Key,
            Order = order,
            RunAsync = (context, cancellationToken) => RunAsync(context, run, cancellationToken),
        };

    private static async Task<AdminActionResult> RunAsync(
        AdminActionContext<AdminUserRef> context,
        Func<IAdminUserService, AdminActionContext<AdminUserRef>, CancellationToken, Task<AdminActionResult>> run,
        CancellationToken cancellationToken)
    {
        try
        {
            return await run(context.Services.GetRequiredService<IAdminUserService>(), context, cancellationToken).ConfigureAwait(false);
        }
        catch (AdminUserStoreException ex)
        {
            // The store already logged it. The audit gets the type of the store's own exception
            // (TaskCanceledException for a timeout), as for the other user writes.
            var reason = (ex.InnerException ?? ex).GetType().Name;
            return AdminActionResult.FailureForAudit(ex.TimedOut ? "UserWriteTimeout" : "UserWriteFailed", reason);
        }
    }

    private static async Task<AdminActionResult> SetBlockedAsync(IAdminUserService users, AdminUserType type, AdminActionContext<AdminUserRef> context, bool blocked, CancellationToken cancellationToken)
    {
        var result = await users.SetBlockedAsync(type, context.Target.UserId, blocked, context.Reason!, cancellationToken).ConfigureAwait(false);
        return Result(type, result, Blocked(blocked), blocked ? "UserBlockedDone" : "UserUnblockedDone", m => StoreText(context, type, m));
    }

    private static async Task<AdminActionResult> ResetPasswordAsync(IAdminUserService users, AdminUserType type, AdminActionContext<AdminUserRef> context, CancellationToken cancellationToken)
    {
        var result = await users.SendPasswordResetAsync(type, context.Target.UserId, context.Reason!, cancellationToken).ConfigureAwait(false);
        return Result(type, result, null, "UserPasswordResetSent", m => StoreText(context, type, m));
    }

    private static string StoreText(AdminActionContext<AdminUserRef> context, AdminUserType type, string message) =>
        context.Services.GetRequiredService<AdminUserValues>().Label(type, message);
}
