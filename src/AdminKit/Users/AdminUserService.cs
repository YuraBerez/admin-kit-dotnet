using AdminKit.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit.Users;

/// <summary>A store call failed: it threw, returned bad data, or did not answer in time.</summary>
internal sealed class AdminUserStoreException(string userType, string operation, bool timedOut, Exception? innerException = null)
    : Exception($"The user store of type '{userType}' {(timedOut ? "did not answer in time" : "failed")} in {operation}.", innerException)
{
    public string UserType { get; } = userType;

    public string Operation { get; } = operation;

    /// <summary>True when the store did not answer in <see cref="AdminUserTypeOptions.StoreTimeout"/>.</summary>
    public bool TimedOut { get; } = timedOut;
}

/// <summary>The only path from the user pages to a user store. Every method checks its permission first.</summary>
internal interface IAdminUserService
{
    /// <summary>One page of users. Needs <c>users.&lt;key&gt;.read</c>.</summary>
    /// <exception cref="ArgumentException">The query breaks a rule (before any permission check or store call).</exception>
    /// <exception cref="AdminForbiddenException">The admin may not read the type.</exception>
    /// <exception cref="AdminUserStoreException">The store failed or did not answer in time.</exception>
    Task<AdminUserList> SearchAsync(AdminUserType type, AdminUserQuery query, CancellationToken cancellationToken = default);

    /// <summary>The user, or null when the store does not know the ID for this type. Needs <c>users.&lt;key&gt;.read</c>.</summary>
    /// <exception cref="AdminForbiddenException">The admin may not read the type.</exception>
    /// <exception cref="AdminUserStoreException">The store failed or did not answer in time.</exception>
    Task<AdminUserDetails?> FindAsync(AdminUserType type, string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes profile fields of the user that the page loaded. Needs <c>users.&lt;key&gt;.read</c> and
    /// <c>users.&lt;key&gt;.edit</c> (checked on the database path). Audited as <c>users.&lt;key&gt;.edit</c>.
    /// </summary>
    /// <param name="type">The user type.</param>
    /// <param name="loaded">The details that the form showed: the user ID, the old values and the version.</param>
    /// <param name="changes">Only the changed editable fields, by key, as values of their kinds.</param>
    /// <param name="reason">The optional reason of the admin.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The store result; <see cref="AdminUserError.NotFound"/> when the store does not know the user.</returns>
    /// <exception cref="ArgumentException">A change or the reason breaks a rule (before any permission check or store call).</exception>
    /// <exception cref="InvalidOperationException">The type does not use the capability EditProfile.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not edit the type.</exception>
    /// <exception cref="AdminUserStoreException">The store failed or did not answer in time.</exception>
    Task<AdminUserResult> UpdateProfileAsync(AdminUserType type, AdminUserDetails loaded, IReadOnlyDictionary<string, object?> changes, string? reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts an email change of the user that the page loaded. Needs <c>users.&lt;key&gt;.read</c> and
    /// the sensitive <c>users.&lt;key&gt;.change_email</c> (checked on the database path). Audited as
    /// <c>users.&lt;key&gt;.change_email</c>, without an address.
    /// </summary>
    /// <param name="type">The user type.</param>
    /// <param name="loaded">The details that the page showed: the user ID and the current email.</param>
    /// <param name="newEmail">The new email, trimmed.</param>
    /// <param name="reason">The reason of the admin (required).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The store result; <see cref="AdminUserError.NotFound"/> when the store does not know the user.</returns>
    /// <exception cref="ArgumentException">The email or the reason breaks a rule (before any permission check or store call).</exception>
    /// <exception cref="InvalidOperationException">The type does not use the capability ChangeEmail.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not change the email (also: no MFA session).</exception>
    /// <exception cref="AdminUserStoreException">The store failed or did not answer in time.</exception>
    Task<AdminUserResult> RequestEmailChangeAsync(AdminUserType type, AdminUserDetails loaded, string newEmail, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Blocks or unblocks a user: the call of the actions <c>users.&lt;key&gt;.block</c> and
    /// <c>.unblock</c>. Needs <c>users.&lt;key&gt;.read</c> and the sensitive <c>users.&lt;key&gt;.block</c>
    /// (checked on the database path). Not audited here: the action runner audits the run.
    /// </summary>
    /// <param name="type">The user type.</param>
    /// <param name="userId">The user ID (1 to 200 characters).</param>
    /// <param name="blocked">True to block, false to unblock.</param>
    /// <param name="reason">The reason of the admin (required).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The store result; <see cref="AdminUserError.NotFound"/> when the store does not know the user.</returns>
    /// <exception cref="ArgumentException">The user ID or the reason breaks a rule (before any permission check or store call).</exception>
    /// <exception cref="InvalidOperationException">The type does not use the capability Block.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not block (also: no MFA session).</exception>
    /// <exception cref="AdminUserStoreException">The store failed or did not answer in time.</exception>
    Task<AdminUserResult> SetBlockedAsync(AdminUserType type, string userId, bool blocked, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the store to send a password reset message: the call of the action
    /// <c>users.&lt;key&gt;.reset_password</c>. Needs <c>users.&lt;key&gt;.read</c> and the sensitive
    /// <c>users.&lt;key&gt;.reset_password</c> (checked on the database path). Not audited here: the
    /// action runner audits the run.
    /// </summary>
    /// <param name="type">The user type.</param>
    /// <param name="userId">The user ID (1 to 200 characters).</param>
    /// <param name="reason">The reason of the admin (required).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The store result; <see cref="AdminUserError.NotFound"/> when the store does not know the user.</returns>
    /// <exception cref="ArgumentException">The user ID or the reason breaks a rule (before any permission check or store call).</exception>
    /// <exception cref="InvalidOperationException">The type does not use the capability ResetPassword.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not reset passwords (also: no MFA session).</exception>
    /// <exception cref="AdminUserStoreException">The store failed or did not answer in time.</exception>
    Task<AdminUserResult> SendPasswordResetAsync(AdminUserType type, string userId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs one read of the stats store of the type (dashboard widgets) in one child scope with the timeout of the type.
    /// Needs <c>users.&lt;key&gt;.read</c>.
    /// </summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="type">The user type.</param>
    /// <param name="operation">The name of the read, for the log.</param>
    /// <param name="read">The read. It must use only the members of the parts that the store supports.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The result of <paramref name="read"/>.</returns>
    /// <exception cref="InvalidOperationException">The store of the type does not implement <see cref="IAdminUserStatsStore"/>.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not read the type.</exception>
    /// <exception cref="AdminUserStoreException">The store failed or did not answer in time.</exception>
    Task<T> ReadStatsAsync<T>(AdminUserType type, string operation, Func<IAdminUserStatsStore, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default);
}

/// <summary>
/// Calls the keyed store of a user type in a new DI scope per call: in a Blazor circuit a scoped
/// store (for example over a host <c>DbContext</c>) must not live as long as the tab. The child
/// scope gets the admin principal, the remote IP and the correlation ID of the caller's
/// <see cref="AdminContext"/>. Each call has a token linked to the caller's token and the store
/// timeout, and AdminKit stops waiting at the timeout even when the store ignores the token; the
/// scope of such a call is disposed when the call ends.
/// <para>
/// A write checks its input first, then the permissions in a short unit of work (the database path,
/// not the cache), then runs in one child scope: <see cref="IAdminAuditLog.WriteAroundAsync{T}(AdminAuditEntry, Func{CancellationToken, Task{T}}, Func{T, AdminAuditResult}, CancellationToken)"/>
/// of that scope around a <see cref="IAdminUserStore.FindAsync"/> guard and the store write. When the
/// guard does not find the user (type scope), the write returns not found and the write method is
/// not called. A store exception or a cancel (also the timeout) is audited as failed with its type name.
/// The action writes (block, unblock, reset password) do the same steps without the audit: the
/// action runner already writes the audit entries of the run around them.
/// </para>
/// </summary>
internal sealed partial class AdminUserService(
    IAdminAuthorization authorization,
    IAdminUnitOfWork unitOfWork,
    AdminContext context,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<AdminUserService> logger) : IAdminUserService
{
    public const int MaxUserIdLength = 200;

    public async Task<AdminUserList> SearchAsync(AdminUserType type, AdminUserQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        AdminUserQueries.Check(type, query);
        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);

        var list = await CallAsync(type, "search", null, (store, _, ct) => store.SearchAsync(query, ct), cancellationToken).ConfigureAwait(false);
        if (list?.Items is null)
        {
            LogBadData(logger, type.Key, "search");
            throw new AdminUserStoreException(type.Key, "search", timedOut: false);
        }

        var items = new List<AdminUserSummary>(Math.Min(list.Items.Count, query.PageSize));

        // A repeated ID (for example a join with offset paging) shows once: the rows are keyed by ID.
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list.Items)
        {
            if (item is null || item.Id is not { Length: > 0 and <= MaxUserIdLength } || string.IsNullOrWhiteSpace(item.DisplayName) || ids.Contains(item.Id))
            {
                LogBadData(logger, type.Key, "search");
                continue;
            }

            if (items.Count == query.PageSize)
            {
                LogTooManyItems(logger, type.Key, list.Items.Count, query.PageSize);
                break;
            }

            ids.Add(item.Id);
            items.Add(item);
        }

        return new AdminUserList { Items = items, TotalCount = list.TotalCount is >= 0 ? list.TotalCount : null, HasMore = list.HasMore };
    }

    public async Task<T> ReadStatsAsync<T>(AdminUserType type, string operation, Func<IAdminUserStatsStore, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(read);
        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await CallAsync(
            type,
            operation,
            null,
            (store, _, ct) => store is IAdminUserStatsStore stats
                ? read(stats, ct)
                : throw new InvalidOperationException($"The user store of type '{type.Key}' does not implement IAdminUserStatsStore."),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminUserDetails?> FindAsync(AdminUserType type, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (userId is not { Length: > 0 and <= MaxUserIdLength })
        {
            return null;
        }

        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);
        var details = await CallAsync(type, "find", userId, (store, _, ct) => store.FindAsync(userId, ct), cancellationToken).ConfigureAwait(false);
        if (details is null)
        {
            return null;
        }

        // Bad data, or another user than the one asked for: not found.
        if (!string.Equals(details.Id, userId, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(details.DisplayName))
        {
            LogBadData(logger, type.Key, "find");
            return null;
        }

        return details;
    }

    public Task<AdminUserResult> UpdateProfileAsync(AdminUserType type, AdminUserDetails loaded, IReadOnlyDictionary<string, object?> changes, string? reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(changes);
        CheckUser(loaded);
        if (changes.Count == 0)
        {
            throw new ArgumentException("No field changed.", nameof(changes));
        }

        foreach (var (key, value) in changes)
        {
            // The message names the key, never the value (it can be personal data).
            var error = type.Field(key) is { } field ? AdminUserEdits.Check(field, value) : "not a field";
            if (error is not null)
            {
                throw new ArgumentException($"The change of '{key}' breaks a rule of the user type '{type.Key}' ({error}).", nameof(changes));
            }
        }

        if (AdminUserEdits.CheckReason(reason, required: false, out var trimmed) is not null)
        {
            throw new ArgumentException("The reason must be at most 1,000 characters.", nameof(reason));
        }

        RequireCapability(type, AdminUserCapabilities.EditProfile);
        var copy = new Dictionary<string, object?>(changes, StringComparer.Ordinal);
        var change = new AdminUserProfileChange { UserId = loaded.Id, Changes = copy, Version = loaded.Version, Reason = trimmed };
        var entry = new AdminAuditEntry(
            type.Permission(AdminUserVerbs.Edit),
            type.Key,
            loaded.Id,
            Before: AdminUserAudit.Profile(type, copy, k => loaded.Values.GetValueOrDefault(k)),
            Reason: trimmed);
        var after = AdminUserAudit.Profile(type, copy, k => copy[k]);
        return WriteAsync(type, AdminUserVerbs.Edit, "edit", loaded.Id, entry, after, (store, ct) => ((IAdminUserProfileStore)store).UpdateProfileAsync(change, ct), cancellationToken);
    }

    public Task<AdminUserResult> RequestEmailChangeAsync(AdminUserType type, AdminUserDetails loaded, string newEmail, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(loaded);
        CheckUser(loaded);
        if (AdminUserEdits.CheckEmail(newEmail, loaded.Email) is { } error)
        {
            throw new ArgumentException($"The new email breaks a rule ({error}).", nameof(newEmail));
        }

        if (AdminUserEdits.CheckReason(reason, required: true, out var trimmed) is not null)
        {
            throw new ArgumentException("The reason is required and must be at most 1,000 characters.", nameof(reason));
        }

        RequireCapability(type, AdminUserCapabilities.ChangeEmail);
        var change = new AdminUserEmailChange { UserId = loaded.Id, NewEmail = newEmail, Reason = trimmed! };
        var entry = new AdminAuditEntry(type.Permission(AdminUserVerbs.ChangeEmail), type.Key, loaded.Id, Reason: trimmed);
        return WriteAsync(type, AdminUserVerbs.ChangeEmail, "change_email", loaded.Id, entry, AdminUserAudit.EmailChange(type), (store, ct) => ((IAdminUserEmailStore)store).RequestEmailChangeAsync(change, ct), cancellationToken);
    }

    public Task<AdminUserResult> SetBlockedAsync(AdminUserType type, string userId, bool blocked, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        var trimmed = CheckAction(userId, reason);
        RequireCapability(type, AdminUserCapabilities.Block);
        var change = new AdminUserBlockChange { UserId = userId, Blocked = blocked, Reason = trimmed };
        return WriteAsync(type, AdminUserVerbs.Block, blocked ? "block" : "unblock", userId, null, null, (store, ct) => ((IAdminUserBlockStore)store).SetBlockedAsync(change, ct), cancellationToken);
    }

    public Task<AdminUserResult> SendPasswordResetAsync(AdminUserType type, string userId, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        var trimmed = CheckAction(userId, reason);
        RequireCapability(type, AdminUserCapabilities.ResetPassword);
        var request = new AdminUserPasswordReset { UserId = userId, Reason = trimmed };
        return WriteAsync(type, AdminUserVerbs.ResetPassword, "reset_password", userId, null, null, (store, ct) => ((IAdminUserPasswordStore)store).SendPasswordResetAsync(request, ct), cancellationToken);
    }

    private static void CheckUser(AdminUserDetails loaded)
    {
        if (loaded.Id is not { Length: > 0 and <= MaxUserIdLength })
        {
            throw new ArgumentException("The user ID must be 1 to 200 characters.", nameof(loaded));
        }
    }

    /// <summary>Checks the user ID and the required reason of an action write; returns the trimmed reason.</summary>
    private static string CheckAction(string userId, string reason)
    {
        if (userId is not { Length: > 0 and <= MaxUserIdLength })
        {
            throw new ArgumentException("The user ID must be 1 to 200 characters.", nameof(userId));
        }

        if (AdminUserEdits.CheckReason(reason, required: true, out var trimmed) is not null)
        {
            throw new ArgumentException("The reason is required and must be at most 1,000 characters.", nameof(reason));
        }

        return trimmed!;
    }

    private static void RequireCapability(AdminUserType type, AdminUserCapabilities capability)
    {
        if (!type.Has(capability))
        {
            throw new InvalidOperationException($"The user type '{type.Key}' does not use the capability {capability}.");
        }
    }

    private async Task<AdminUserResult> WriteAsync(
        AdminUserType type,
        string verb,
        string operation,
        string userId,
        AdminAuditEntry? entry,
        object? after,
        Func<IAdminUserStore, CancellationToken, Task<AdminUserResult>> write,
        CancellationToken cancellationToken)
    {
        // The control: a short unit, so the check reads the database and not the cache (a revoke
        // after the page rendered denies the write). The detail page that holds the control needs read.
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), ct).ConfigureAwait(false);
                await authorization.EnsurePermissionAsync(type.Permission(verb), ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);

        return await CallAsync(
            type,
            operation,
            userId,
            (store, services, ct) => entry is null
                ? GuardedWriteAsync(store, ct)
                : services.GetRequiredService<IAdminAuditLog>().WriteAroundAsync(entry, c => GuardedWriteAsync(store, c), r => AdminUserAudit.Result(type, r, after), ct),
            cancellationToken).ConfigureAwait(false);

        async Task<AdminUserResult> GuardedWriteAsync(IAdminUserStore store, CancellationToken c)
        {
            // Type scope guard: a user that the store of this type does not find is not changed.
            var found = await store.FindAsync(userId, c).ConfigureAwait(false);
            if (found is null || !string.Equals(found.Id, userId, StringComparison.Ordinal))
            {
                return AdminUserResult.NotFound();
            }

            return await write(store, c).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The user store of type '{type.Key}' returned null from {operation}. Return an AdminUserResult.");
        }
    }

    private static readonly TimeSpan CancellationGrace = TimeSpan.FromSeconds(5);

    /// <summary>Runs one store call in a child scope with the timeout of the type. The call gets the store and the services of the scope.</summary>
    internal async Task<T> CallAsync<T>(AdminUserType type, string operation, string? userId, Func<IAdminUserStore, IServiceProvider, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        Task<T>? task = null;
        using var timeout = new CancellationTokenSource(type.StoreTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            scope.ServiceProvider.GetRequiredService<AdminContext>().CopyFrom(context);
            var store = scope.ServiceProvider.GetRequiredKeyedService<IAdminUserStore>(type.Key);
            task = call(store, scope.ServiceProvider, linked.Token);
            return await task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            LogTimeout(logger, type.Key, operation, type.StoreTimeout);
            throw new AdminUserStoreException(type.Key, operation, timedOut: true, ex);
        }
        catch (Exception ex) when (ex is not AdminForbiddenException && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            LogStoreFailed(logger, type.Key, operation, userId, ex);
            throw new AdminUserStoreException(type.Key, operation, timedOut: false, ex);
        }
        finally
        {
            if (task is null || task.IsCompleted)
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                // The store did not stop yet: its scope lives until the call ends.
                _ = DisposeWhenDoneAsync(task, scope, type.Key, operation);
            }
        }
    }

    private async Task DisposeWhenDoneAsync(Task call, AsyncServiceScope scope, string userType, string operation)
    {
        try
        {
            // A store that honors the token needs a moment to stop; only one still running after the grace ignores it.
            using var grace = new CancellationTokenSource();
            var delay = Task.Delay(CancellationGrace, time, grace.Token);
            if (await Task.WhenAny(call, delay).ConfigureAwait(false) != call)
            {
                LogNotCancelled(logger, userType, operation);
            }

            await grace.CancelAsync().ConfigureAwait(false);
            await call.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Already reported as a timeout; the late result is dropped.
        }
        finally
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 120, Level = LogLevel.Error, Message = "The user store of type '{UserType}' failed in {Operation} (user {UserId}).")]
    private static partial void LogStoreFailed(ILogger logger, string userType, string operation, string? userId, Exception exception);

    [LoggerMessage(EventId = 121, Level = LogLevel.Warning, Message = "The user store of type '{UserType}' did not answer {Operation} in {Timeout}.")]
    private static partial void LogTimeout(ILogger logger, string userType, string operation, TimeSpan timeout);

    [LoggerMessage(EventId = 122, Level = LogLevel.Warning, Message = "The user store of type '{UserType}' did not honor cancellation in {Operation}. Its scope is disposed when the call ends.")]
    private static partial void LogNotCancelled(ILogger logger, string userType, string operation);

    [LoggerMessage(EventId = 123, Level = LogLevel.Warning, Message = "The user store of type '{UserType}' returned a user without a valid ID or display name, a repeated ID, or another user, in {Operation}. It is skipped.")]
    private static partial void LogBadData(ILogger logger, string userType, string operation);

    [LoggerMessage(EventId = 124, Level = LogLevel.Warning, Message = "The user store of type '{UserType}' returned {Count} users for a page of {PageSize}. The extra users are dropped.")]
    private static partial void LogTooManyItems(ILogger logger, string userType, int count, int pageSize);
}
