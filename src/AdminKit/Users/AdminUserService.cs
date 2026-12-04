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
}

/// <summary>
/// Calls the keyed store of a user type in a new DI scope per call: in a Blazor circuit a scoped
/// store (for example over a host <c>DbContext</c>) must not live as long as the tab. The child
/// scope gets the admin principal, the remote IP and the correlation ID of the caller's
/// <see cref="AdminContext"/>. Each call has a token linked to the caller's token and the store
/// timeout, and AdminKit stops waiting at the timeout even when the store ignores the token; the
/// scope of such a call is disposed when the call ends.
/// </summary>
internal sealed partial class AdminUserService(
    IAdminAuthorization authorization,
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

        var list = await CallAsync(type, "search", null, (store, ct) => store.SearchAsync(query, ct), cancellationToken).ConfigureAwait(false);
        if (list?.Items is null)
        {
            LogBadData(logger, type.Key, "search");
            throw new AdminUserStoreException(type.Key, "search", timedOut: false);
        }

        var items = new List<AdminUserSummary>(Math.Min(list.Items.Count, query.PageSize));
        foreach (var item in list.Items)
        {
            if (item is null || item.Id is not { Length: > 0 and <= MaxUserIdLength } || string.IsNullOrWhiteSpace(item.DisplayName))
            {
                LogBadData(logger, type.Key, "search");
                continue;
            }

            if (items.Count == query.PageSize)
            {
                LogTooManyItems(logger, type.Key, list.Items.Count, query.PageSize);
                break;
            }

            items.Add(item);
        }

        return new AdminUserList { Items = items, TotalCount = list.TotalCount is >= 0 ? list.TotalCount : null, HasMore = list.HasMore };
    }

    public async Task<AdminUserDetails?> FindAsync(AdminUserType type, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (userId is not { Length: > 0 and <= MaxUserIdLength })
        {
            return null;
        }

        await authorization.EnsurePermissionAsync(type.Permission(AdminUserVerbs.Read), cancellationToken).ConfigureAwait(false);
        var details = await CallAsync(type, "find", userId, (store, ct) => store.FindAsync(userId, ct), cancellationToken).ConfigureAwait(false);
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

    private static readonly TimeSpan CancellationGrace = TimeSpan.FromSeconds(5);

    /// <summary>Runs one store call in a child scope with the timeout of the type.</summary>
    internal async Task<T> CallAsync<T>(AdminUserType type, string operation, string? userId, Func<IAdminUserStore, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        Task<T>? task = null;
        using var timeout = new CancellationTokenSource(type.StoreTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            scope.ServiceProvider.GetRequiredService<AdminContext>().CopyFrom(context);
            var store = scope.ServiceProvider.GetRequiredKeyedService<IAdminUserStore>(type.Key);
            task = call(store, linked.Token);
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

    [LoggerMessage(EventId = 123, Level = LogLevel.Warning, Message = "The user store of type '{UserType}' returned a user without a valid ID or display name, or another user, in {Operation}. It is skipped.")]
    private static partial void LogBadData(ILogger logger, string userType, string operation);

    [LoggerMessage(EventId = 124, Level = LogLevel.Warning, Message = "The user store of type '{UserType}' returned {Count} users for a page of {PageSize}. The extra users are dropped.")]
    private static partial void LogTooManyItems(ILogger logger, string userType, int count, int pageSize);
}
