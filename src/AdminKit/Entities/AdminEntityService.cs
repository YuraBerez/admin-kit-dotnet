using AdminKit.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit.Entities;

/// <summary>The only path from the entity pages to the host data. Every method checks its permission first.</summary>
internal interface IAdminEntityService
{
    /// <summary>One page of rows. Needs <c>entities.&lt;key&gt;.read</c>.</summary>
    /// <exception cref="ArgumentException">The query breaks a rule (before any permission check or database call).</exception>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityPage> SearchAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// The row with the key, or null when the base scope does not have it. Needs
    /// <c>entities.&lt;key&gt;.read</c>. Sensitive values are loaded only for an admin with
    /// <c>entities.&lt;key&gt;.update</c>; else they are <see cref="AdminEntityValues.Masked"/>.
    /// </summary>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs each read in a new DI scope (the host context of a Blazor circuit must not live as long as
/// the tab), with the admin context of the caller, a token linked to the caller's token and the
/// entity timeout. AdminKit stops waiting at the timeout even when the provider ignores the token.
/// A failure is logged with the entity key and the operation; the message has no value and no search text.
/// </summary>
internal sealed partial class AdminEntityService(
    IAdminAuthorization authorization,
    AdminContext context,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<AdminEntityService> logger) : IAdminEntityService
{
    /// <summary>The highest page index (offset paging over a very deep page is not useful).</summary>
    public const int MaxPageIndex = 100_000;

    private static readonly TimeSpan CancellationGrace = TimeSpan.FromSeconds(5);

    public async Task<AdminEntityPage> SearchAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        Check(entity, query);
        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await CallAsync(entity, "search", (services, ct) => entity.QueryAsync(services, query, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (id is not { Length: > 0 and <= 200 })
        {
            return null;
        }

        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        var sensitive = entity.Has(AdminEntityOperations.Update)
            && await authorization.HasPermissionAsync(entity.Permission(AdminEntityVerbs.Update), cancellationToken).ConfigureAwait(false);
        return await CallAsync(entity, "find", (services, ct) => entity.FindAsync(services, id, sensitive, ct), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The query rules: page and size, search length, and filters and a sort on registered columns with values of their type.</summary>
    internal static void Check(AdminEntity entity, AdminEntityQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.PageIndex is < 0 or > MaxPageIndex)
        {
            throw new ArgumentException($"PageIndex must be 0 to {MaxPageIndex}.", nameof(query));
        }

        if (query.PageSize is < 1 or > AdminEntityQuery.MaxPageSize)
        {
            throw new ArgumentException($"PageSize must be 1 to {AdminEntityQuery.MaxPageSize}.", nameof(query));
        }

        if (query.Search is { } search && (string.IsNullOrWhiteSpace(search) || search.Length > AdminEntityQuery.MaxSearchLength))
        {
            throw new ArgumentException($"Search must have 1 to {AdminEntityQuery.MaxSearchLength} characters.", nameof(query));
        }

        if (query.SortBy is { } sort && entity.Column(sort) is not { Sortable: true })
        {
            throw new ArgumentException($"The column '{sort}' cannot sort.", nameof(query));
        }

        foreach (var (key, filter) in query.Filters)
        {
            if (entity.Column(key) is not { FilterKind: { } kind } column)
            {
                throw new ArgumentException($"The column '{key}' has no filter.", nameof(query));
            }

            var ok = kind == AdminFilterKind.Range
                ? (filter.Min is not null || filter.Max is not null) && Fits(column, filter.Min) && Fits(column, filter.Max) && filter.Value is null
                : filter.Value is not null && Fits(column, filter.Value) && filter.Min is null && filter.Max is null
                    && (filter.Value is not string text || (!string.IsNullOrWhiteSpace(text) && text.Length <= AdminEntityQuery.MaxSearchLength));
            if (!ok)
            {
                throw new ArgumentException($"The filter of the column '{key}' has a value that does not fit the column.", nameof(query));
            }
        }
    }

    private static bool Fits(AdminEntityMember column, object? value) => value is null || value.GetType() == column.Underlying;

    private async Task<T> CallAsync<T>(AdminEntity entity, string operation, Func<IServiceProvider, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        Task<T>? task = null;
        using var timeout = new CancellationTokenSource(entity.Timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            scope.ServiceProvider.GetRequiredService<AdminContext>().CopyFrom(context);
            task = call(scope.ServiceProvider, linked.Token);
            return await task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            LogTimeout(logger, entity.Key, operation, entity.Timeout);
            throw new AdminEntityException(entity.Key, operation, timedOut: true, ex);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            LogFailed(logger, entity.Key, operation, ex);
            throw new AdminEntityException(entity.Key, operation, timedOut: false, ex);
        }
        finally
        {
            if (task is null || task.IsCompleted)
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                // The query did not stop yet: its scope (and context) lives until the call ends.
                _ = DisposeWhenDoneAsync(task, scope);
            }
        }
    }

    private async Task DisposeWhenDoneAsync(Task call, AsyncServiceScope scope)
    {
        try
        {
            using var grace = new CancellationTokenSource();
            var delay = Task.Delay(CancellationGrace, time, grace.Token);
            await Task.WhenAny(call, delay).ConfigureAwait(false);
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

    // EF Core puts parameter values in an exception only with EnableSensitiveDataLogging, a host setting.
    [LoggerMessage(EventId = 130, Level = LogLevel.Error, Message = "The entity '{Entity}' failed in {Operation}.")]
    private static partial void LogFailed(ILogger logger, string entity, string operation, Exception exception);

    [LoggerMessage(EventId = 131, Level = LogLevel.Warning, Message = "The entity '{Entity}' did not answer {Operation} in {Timeout}.")]
    private static partial void LogTimeout(ILogger logger, string entity, string operation, TimeSpan timeout);
}
