using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling;

/// <summary>The catalog as the admin sees it.</summary>
/// <param name="Catalog">The current catalog of the host.</param>
/// <param name="Editable">True when the host registered an <see cref="IEntitlementCatalogStore"/>.</param>
internal sealed record BillingCatalogView(EntitlementCatalog Catalog, bool Editable);

/// <summary>
/// The only path from the billing UI to StoreBilling (docs/plans/subscriptions.md, sections 7 and 9).
/// Every method checks its permission first. Every SDK call runs in its own child scope (the SDK
/// services and the host <c>DbContext</c> are scoped, and a circuit scope lives as long as the
/// browser tab) with the operation timeout. A failure is logged with the operation, never with a
/// store key, a token or a reason, and thrown as a <see cref="BillingException"/>.
/// </summary>
internal sealed partial class BillingService(
    IServiceScopeFactory scopes,
    IAdminAuthorization access,
    BillingSettings settings,
    IServiceProviderIsService services,
    IAdminUnitOfWork unitOfWork,
    IAdminAuditLog audit,
    IAdminContext context,
    TimeProvider time,
    ILogger<BillingService> logger)
{
    /// <summary>The audit action of a catalog change.</summary>
    public const string CatalogAuditAction = "billing.catalog.update";

    /// <summary>The audit target type of a catalog change (the target ID is null).</summary>
    public const string CatalogAuditTarget = "billing_catalog";

    private static readonly TimeSpan CancellationGrace = TimeSpan.FromSeconds(5);

    /// <summary>Reads the catalog (<c>billing.read</c>).</summary>
    public async Task<BillingCatalogView> GetCatalogAsync(CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(BillingPermissions.Read, cancellationToken).ConfigureAwait(false);
        var catalog = await CallAsync(
            "catalog.read",
            static async (provider, ct) => await provider.GetRequiredService<IEntitlementCatalogProvider>().GetCatalogAsync(ct).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        return new BillingCatalogView(catalog, services.IsService(typeof(IEntitlementCatalogStore)));
    }

    /// <summary>
    /// Saves one catalog change (<c>billing.read</c> and <c>billing.catalog</c>; plan sections 6 to
    /// 8). The input is checked first: invalid input throws <see cref="ArgumentException"/> and writes
    /// no audit entry. Then the permissions, then a read of the stored catalog. The audited
    /// operation (<c>billing.catalog.update</c>) refuses a stale <paramref name="expectedVersion"/>,
    /// applies the change, builds the catalog with <see cref="EntitlementCatalog.Create"/> and saves
    /// it with <see cref="IEntitlementCatalogStore.SaveCatalogAsync"/> and the version check.
    /// </summary>
    /// <param name="change">The change.</param>
    /// <param name="expectedVersion">The catalog version that the page showed.</param>
    /// <param name="reason">An optional reason for the audit, at most 500 characters.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <exception cref="InvalidOperationException">No <see cref="IEntitlementCatalogStore"/> is registered.</exception>
    public async Task<CatalogSaveResult> SaveCatalogChangeAsync(CatalogChange change, string expectedVersion, string? reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentException.ThrowIfNullOrEmpty(expectedVersion);
        if (CatalogChanges.Check(change, reason) is { } error)
        {
            throw new ArgumentException($"The catalog change is not valid: {error}.", nameof(change));
        }

        if (!services.IsService(typeof(IEntitlementCatalogStore)))
        {
            throw new InvalidOperationException("No IEntitlementCatalogStore is registered: the catalog is read-only in the admin.");
        }

        change = CatalogChanges.Normalize(change);

        // A short unit, so the check reads the database and not the cache (a revoke after the page rendered denies the write).
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await access.EnsurePermissionAsync(BillingPermissions.Read, ct).ConfigureAwait(false);
                await access.EnsurePermissionAsync(BillingPermissions.Catalog, ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);

        var current = await CallAsync(
            "catalog.read",
            static async (provider, ct) => await provider.GetRequiredService<IEntitlementCatalogStore>().GetCatalogAsync(ct).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        var after = CatalogChanges.Shape(change, CatalogChanges.After(change));
        var entry = new AdminAuditEntry(
            CatalogAuditAction,
            CatalogAuditTarget,
            null,
            Before: CatalogChanges.Shape(change, CatalogChanges.Find(current, change)),
            After: after,
            Reason: CatalogChanges.Reason(reason));

        // The audit log of the circuit scope (its IAdminContext is the acting admin). The child scope and the
        // timeout are inside the audited operation (plan section 9): the timeout covers only the store, and a
        // timeout writes its failed entry (with the cancel exception type) before the method throws.
        return await CallAsync(
            "catalog.save",
            null,
            (provider, ct) => SaveAsync(provider.GetRequiredService<IEntitlementCatalogStore>(), current, change, expectedVersion, ct),
            (run, ct) => audit.WriteAroundAsync(
                entry,
                run,
                r => r.Status switch
                {
                    CatalogSaveStatus.Saved => AdminAuditResult.Succeeded(after),
                    CatalogSaveStatus.Conflict => AdminAuditResult.Failed("conflict"),
                    CatalogSaveStatus.NotFound => AdminAuditResult.Failed("not_found"),
                    _ => AdminAuditResult.Failed("invalid"),
                },
                ct),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<CatalogSaveResult> SaveAsync(IEntitlementCatalogStore store, EntitlementCatalog current, CatalogChange change, string expectedVersion, CancellationToken cancellationToken)
    {
        if (!string.Equals(current.Version, expectedVersion, StringComparison.Ordinal))
        {
            return new CatalogSaveResult(CatalogSaveStatus.Conflict);
        }

        var (result, catalog) = CatalogChanges.Apply(current, change);
        if (catalog is null)
        {
            return result;
        }

        return await store.SaveCatalogAsync(catalog, expectedVersion, cancellationToken).ConfigureAwait(false)
            ? result
            : new CatalogSaveResult(CatalogSaveStatus.Conflict);
    }

    /// <summary>Runs one SDK call in a child scope with the operation timeout. The call gets the services of the scope.</summary>
    private Task<T> CallAsync<T>(string operation, Func<IServiceProvider, CancellationToken, Task<T>> call, CancellationToken cancellationToken) =>
        CallAsync(operation, null, call, static (run, ct) => run(ct), cancellationToken);

    /// <summary>Runs one SDK call for a user in a child scope with the operation timeout. A failure log names the user type and the user ID.</summary>
    private Task<T> CallAsync<T>(string operation, AdminUserRef? user, Func<IServiceProvider, CancellationToken, Task<T>> call, CancellationToken cancellationToken) =>
        CallAsync(operation, user, call, static (run, ct) => run(ct), cancellationToken);

    /// <summary>
    /// Runs one SDK call in a child scope with the operation timeout, inside <paramref name="around"/>
    /// (for example an audited operation). The scope and the timeout start only when
    /// <paramref name="around"/> runs the call, so the timeout does not cover the work around it, and
    /// <paramref name="around"/> sees the original exception. A failure is thrown as
    /// <see cref="BillingException"/> after <paramref name="around"/> ends; its log names the user
    /// type and the user ID when <paramref name="user"/> is set.
    /// </summary>
    private async Task<T> CallAsync<T>(
        string operation,
        AdminUserRef? user,
        Func<IServiceProvider, CancellationToken, Task<T>> call,
        Func<Func<CancellationToken, Task<T>>, CancellationToken, Task<T>> around,
        CancellationToken cancellationToken)
    {
        var timedOut = false;
        try
        {
            return await around(RunAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timedOut && !cancellationToken.IsCancellationRequested)
        {
            LogTimeout(logger, operation, settings.OperationTimeout);
            throw new BillingException(operation, timedOut: true, ex);
        }
        catch (Exception ex) when (ex is not AdminForbiddenException && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            if (user is null)
            {
                LogFailed(logger, operation, ex);
            }
            else
            {
                LogUserFailed(logger, operation, user.UserType, user.UserId, ex);
            }

            throw new BillingException(operation, timedOut: false, ex);
        }

        async Task<T> RunAsync(CancellationToken token)
        {
            var scope = scopes.CreateAsyncScope();
            Task<T>? task = null;
            using var timeout = new CancellationTokenSource(settings.OperationTimeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
            try
            {
                task = call(scope.ServiceProvider, linked.Token);
                return await task.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
            {
                timedOut = true;
                throw;
            }
            finally
            {
                if (task is null || task.IsCompleted)
                {
                    await scope.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    // The SDK did not stop yet: its scope lives until the call ends.
                    _ = DisposeWhenDoneAsync(task, scope, operation);
                }
            }
        }
    }

    private async Task DisposeWhenDoneAsync(Task call, AsyncServiceScope scope, string operation)
    {
        try
        {
            // A call that honors the token needs a moment to stop; only one still running after the grace ignores it.
            using var grace = new CancellationTokenSource();
            var delay = Task.Delay(CancellationGrace, time, grace.Token);
            if (await Task.WhenAny(call, delay).ConfigureAwait(false) != call)
            {
                LogNotCancelled(logger, operation);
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

    [LoggerMessage(EventId = 1210, Level = LogLevel.Error, Message = "The billing operation {Operation} failed.")]
    private static partial void LogFailed(ILogger logger, string operation, Exception exception);

    [LoggerMessage(EventId = 1213, Level = LogLevel.Error, Message = "The billing operation {Operation} failed for the user {UserType}/{UserId}.")]
    private static partial void LogUserFailed(ILogger logger, string operation, string userType, string userId, Exception exception);

    [LoggerMessage(EventId = 1211, Level = LogLevel.Warning, Message = "StoreBilling did not answer {Operation} in {Timeout}.")]
    private static partial void LogTimeout(ILogger logger, string operation, TimeSpan timeout);

    [LoggerMessage(EventId = 1212, Level = LogLevel.Warning, Message = "StoreBilling did not honor cancellation in {Operation}. Its scope is disposed when the call ends.")]
    private static partial void LogNotCancelled(ILogger logger, string operation);
}
