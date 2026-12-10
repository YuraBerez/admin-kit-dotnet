using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using AdminKit.Data;
using AdminKit.Roles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Authorization;

/// <summary>The result of one code role sync.</summary>
/// <param name="Inserted">New code roles.</param>
/// <param name="Updated">Code roles with new permissions or a new name, or back in code.</param>
/// <param name="Removed">Code roles that are no longer declared and are now marked removed.</param>
/// <param name="Conflicts">Declared roles that were not applied, because a custom role has the name.</param>
/// <param name="Skipped">True when a process that started later already synced; this sync wrote nothing.</param>
internal sealed record AdminCodeRoleSyncResult(int Inserted, int Updated, int Removed, IReadOnlyList<string> Conflicts, bool Skipped = false)
{
    public bool IsEmpty => Inserted == 0 && Updated == 0 && Removed == 0 && Conflicts.Count == 0;
}

/// <summary>Makes sure that the code roles are synced before their stored permissions count.</summary>
internal interface IAdminCodeRoleSync
{
    /// <summary>
    /// Runs the sync once per process. A running sync is shared; a call waits for it at most
    /// <c>WaitLimit</c>. Returns false when the sync failed (logged), when the wait limit passed, and
    /// for a short time after a failure; a later call tries again. Until it returns true, code roles
    /// give no permissions (fail closed).
    /// </summary>
    Task<bool> EnsureSyncedAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Makes the <c>code</c> rows of <c>admin.roles</c> equal to <see cref="AdminKitOptions.CodeRoles"/>.
/// It runs after <c>admin-kit migrate</c> and after the migrations on start, or else lazily at the
/// first permission check of the process. One sync is one unit of work under a transaction-level
/// advisory lock, so hosts that sync together do not clash.
/// </summary>
/// <remarks>
/// Rolling deploys (plan risk R10): a sync that writes records the start time of its process in
/// <c>admin.code_role_sync</c>. A sync from a process that started before that time only reads, so
/// an old instance that is still running cannot set its old roles again, also at its first check
/// after the deploy. An old instance that is (re)started after the new ones still can: do not
/// restart old instances during a deploy, and run <c>admin-kit migrate</c> as the deploy step. The
/// start time comes from the clock of each host; the instance is created when the host starts
/// (the start service depends on it) or when a command runs.
/// </remarks>
internal sealed partial class AdminCodeRoleSync(
    IOptions<AdminKitOptions> options,
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory factory,
    AdminPermissionCache cache,
    IAdminRoleAuditHook audit,
    AdminPermissionsChanged changes,
    TimeProvider time,
    ILogger<AdminCodeRoleSync> logger) : IAdminCodeRoleSync, IDisposable
{
    /// <summary>The actor of the sync in <c>updated_by</c>.</summary>
    public const string Actor = "system:role-sync";

    /// <summary>
    /// The key of the transaction-level lock of the sync (<see cref="AdminLock.CodeRoles"/>): the ASCII
    /// text "AdmnKitR" as a 64-bit integer. It never changes, so that every AdminKit version takes the same lock.
    /// </summary>
    internal const long LockKey = 0x41646D6E4B697452;

    /// <summary>After a failed lazy sync, checks do not try again for this time.</summary>
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    /// <summary>A check waits at most this time for a running sync, then goes on without the code roles.</summary>
    internal static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _attemptLock = new();
    private readonly DateTimeOffset _processStartedAt = time.GetUtcNow();
    private volatile bool _synced;
    private long _retryAtTicks;
    private Task<bool>? _attempt;

    public async Task<bool> EnsureSyncedAsync(CancellationToken cancellationToken)
    {
        if (_synced)
        {
            return true;
        }

        // Shortly after a failed sync, checks go on at once without the code roles (plan R4).
        if (IsInBackOff())
        {
            return false;
        }

        Task<bool> attempt;
        lock (_attemptLock)
        {
            if (_attempt is null || _attempt.IsCompleted)
            {
                _attempt = StartAttempt();
            }

            attempt = _attempt;
        }

        // Every check, also the one that started the attempt, waits a short time for it. The attempt
        // has its own connection and transaction. A check inside a unit of work holds that unit's
        // transaction while it waits; if the attempt waits on a lock of that transaction (for
        // example an open insert of a role with the same name), the check goes on after the limit,
        // the unit ends and frees the lock, and the attempt completes. The wait is never unbounded,
        // so this cannot deadlock.
        try
        {
            return await attempt.WaitAsync(WaitLimit, time, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            LogWaitLimit(logger, WaitLimit.TotalSeconds);
            return false;
        }
    }

    /// <summary>Runs the sync now (CLI and start). Errors go to the caller.</summary>
    public async Task<AdminCodeRoleSyncResult> SyncAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    // The attempt is shared by every waiting check and can outlive the check that started it, so it
    // runs without the caller's execution flow (never in the caller's unit of work) and without the
    // caller's cancellation token.
    private Task<bool> StartAttempt()
    {
        if (ExecutionContext.IsFlowSuppressed())
        {
            return Task.Run(AttemptAsync, CancellationToken.None);
        }

        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(AttemptAsync, CancellationToken.None);
        }
    }

    private async Task<bool> AttemptAsync()
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_synced)
            {
                return true;
            }

            if (IsInBackOff())
            {
                return false;
            }

            await RunAsync(CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException or InvalidOperationException or TimeoutException)
        {
            Interlocked.Exchange(ref _retryAtTicks, (time.GetUtcNow() + RetryDelay).UtcTicks);
            LogLazySyncFailed(logger, ex, RetryDelay.TotalSeconds);
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsInBackOff() => time.GetUtcNow().UtcTicks < Interlocked.Read(ref _retryAtTicks);

    private async Task<AdminCodeRoleSyncResult> RunAsync(CancellationToken cancellationToken)
    {
        Task<AdminCodeRoleSyncResult> sync;
        if (unitOfWork.Current is null)
        {
            sync = unitOfWork.ExecuteAsync(SyncInUnitAsync, cancellationToken);
        }
        else
        {
            // A check inside a caller's unit started the sync. It must not join that unit: the sync
            // commits on its own, and a rollback of the caller must not undo it. Without the flow,
            // the new task has no current unit and opens its own.
            using (ExecutionContext.SuppressFlow())
            {
                sync = Task.Run(() => unitOfWork.ExecuteAsync(SyncInUnitAsync, cancellationToken), cancellationToken);
            }
        }

        var result = await sync.ConfigureAwait(false);
        _synced = true;
        if (!result.Skipped)
        {
            LogSynced(logger, result.Inserted, result.Updated, result.Removed, result.Conflicts.Count);
        }

        return result;
    }

    private async Task<AdminCodeRoleSyncResult> SyncInUnitAsync(CancellationToken cancellationToken)
    {
        var context = await factory.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await AdminKitDataSource.DialectOf(options.Value).LockTransactionAsync(context, AdminLock.CodeRoles, cancellationToken).ConfigureAwait(false);

            var declared = options.Value.CodeRoles;
            var hash = Hash(declared);
            var state = await context.CodeRoleSync.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (state is not null && state.ProcessStartedAt > _processStartedAt)
            {
                // A process that started later (a newer deploy) wrote the roles. This one only reads.
                if (!string.Equals(state.RolesHash, hash, StringComparison.Ordinal))
                {
                    LogNewerSync(logger, state.ProcessStartedAt, _processStartedAt);
                }

                return new AdminCodeRoleSyncResult(0, 0, 0, [], Skipped: true);
            }

            var declaredNames = declared.Select(r => r.NormalizedName).ToList();
            var rows = await context.Roles
                .Include(r => r.Permissions)
                .Where(r => r.Kind == AdminRoleKinds.Code || declaredNames.Contains(r.NormalizedName))
                .ToDictionaryAsync(r => r.NormalizedName, StringComparer.Ordinal, cancellationToken)
                .ConfigureAwait(false);

            var now = time.GetUtcNow();
            int inserted = 0, updated = 0, removed = 0;
            var conflicts = new List<string>();
            var audited = new List<(AdminRole Row, AdminRoleSnapshot? Before)>();
            foreach (var role in declared)
            {
                var permissions = role.Permissions.ToHashSet(StringComparer.Ordinal);
                if (!rows.TryGetValue(role.NormalizedName, out var row))
                {
                    var created = new AdminRole
                    {
                        Id = Guid.NewGuid(),
                        Name = role.Name,
                        NormalizedName = role.NormalizedName,
                        Kind = AdminRoleKinds.Code,
                        CreatedAt = now,
                        UpdatedAt = now,
                        UpdatedBy = Actor,
                        Version = 1,
                    };
                    created.Permissions.AddRange(permissions.Order(StringComparer.Ordinal).Select(p => new AdminRolePermission { Permission = p }));
                    context.Roles.Add(created);
                    audited.Add((created, null));
                    inserted++;
                    continue;
                }

                if (!string.Equals(row.Kind, AdminRoleKinds.Code, StringComparison.Ordinal))
                {
                    // Decision Q3: the custom role does not change; the code role is not applied.
                    conflicts.Add(role.Name);
                    LogConflict(logger, role.Name, row.Kind);
                    continue;
                }

                var before = AdminRoleSnapshot.Of(row);
                var changed = SetPermissions(row, permissions);
                if (row.CodeRemovedAt is not null || !string.Equals(row.Name, role.Name, StringComparison.Ordinal))
                {
                    row.CodeRemovedAt = null;
                    row.Name = role.Name;
                    changed = true;
                }

                if (changed)
                {
                    Touch(row, now);
                    audited.Add((row, before));
                    updated++;
                }
            }

            // Decision Q2: a role that is no longer in code fails closed; its assignments stay.
            var declaredSet = declaredNames.ToHashSet(StringComparer.Ordinal);
            foreach (var row in rows.Values.Where(r => r.Kind == AdminRoleKinds.Code && r.CodeRemovedAt is null && !declaredSet.Contains(r.NormalizedName)))
            {
                audited.Add((row, AdminRoleSnapshot.Of(row)));
                row.Permissions.Clear();
                row.CodeRemovedAt = now;
                Touch(row, now);
                removed++;
                LogRemovedFromCode(logger, row.Name);
            }

            if (state is null)
            {
                state = new AdminCodeRoleSyncState { RolesHash = hash };
                context.CodeRoleSync.Add(state);
            }

            state.ProcessStartedAt = _processStartedAt;
            state.RolesHash = hash;
            state.SyncedAt = now;

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            // The audit entries commit with the sync; the events run after the commit.
            var actor = AdminActor.System("role-sync");
            foreach (var (row, before) in audited)
            {
                await audit.OnRoleChangedAsync(
                    new AdminRoleChange(AdminRoleAuditActions.Sync, actor, row.Id, row.Name, before, AdminRoleSnapshot.Of(row)),
                    cancellationToken).ConfigureAwait(false);
                changes.AfterCommit(unitOfWork, new AdminRoleChanged(row.Id, row.Name, AdminRoleAuditActions.Sync));
            }

            // Sets read before the first sync left out the code roles; drop them after the commit.
            cache.InvalidateAfterCommit(unitOfWork);
            return new AdminCodeRoleSyncResult(inserted, updated, removed, conflicts);
        }
    }

    /// <summary>Makes the stored permissions equal to <paramref name="permissions"/>; true when something changed.</summary>
    private static bool SetPermissions(AdminRole row, HashSet<string> permissions)
    {
        var removed = row.Permissions.RemoveAll(p => !permissions.Contains(p.Permission));
        var missing = permissions.Except(row.Permissions.Select(p => p.Permission), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        row.Permissions.AddRange(missing.Select(p => new AdminRolePermission { RoleId = row.Id, Permission = p }));
        return removed > 0 || missing.Count > 0;
    }

    /// <summary>A hash of the declared set: names and sorted permissions, in name order.</summary>
    internal static string Hash(IReadOnlyList<AdminCodeRole> roles)
    {
        var text = new StringBuilder();
        foreach (var role in roles.OrderBy(r => r.NormalizedName, StringComparer.Ordinal))
        {
            text.Append(role.Name).Append('\n')
                .AppendJoin(',', role.Permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void Touch(AdminRole row, DateTimeOffset now)
    {
        row.UpdatedAt = now;
        row.UpdatedBy = Actor;
        row.Version++;
    }

    [LoggerMessage(EventId = 30, Level = LogLevel.Information, Message = "AdminKit synced the code roles: {Inserted} inserted, {Updated} updated, {Removed} removed from code, {Conflicts} not applied.")]
    private static partial void LogSynced(ILogger logger, int inserted, int updated, int removed, int conflicts);

    [LoggerMessage(EventId = 31, Level = LogLevel.Error, Message = "AdminKit did not apply the code role '{Role}': a role of kind '{Kind}' has the same name. Rename the code role or the other role.")]
    private static partial void LogConflict(ILogger logger, string role, string kind);

    [LoggerMessage(EventId = 32, Level = LogLevel.Warning, Message = "The code role '{Role}' is no longer declared in code. It gives no permissions and keeps its assignments; a SuperAdmin can delete it or convert it to a custom role.")]
    private static partial void LogRemovedFromCode(ILogger logger, string role);

    [LoggerMessage(EventId = 33, Level = LogLevel.Error, Message = "AdminKit could not sync the code roles. They give no permissions until a later check syncs them (next try in {Seconds} seconds).")]
    private static partial void LogLazySyncFailed(ILogger logger, Exception exception, double seconds);

    [LoggerMessage(EventId = 35, Level = LogLevel.Warning, Message = "An AdminKit permission check waited {Seconds} seconds for the code role sync and goes on without the code roles.")]
    private static partial void LogWaitLimit(ILogger logger, double seconds);

    [LoggerMessage(EventId = 34, Level = LogLevel.Warning, Message = "AdminKit did not sync the code roles of this process: a process that started at {SyncedStart} (this one at {ThisStart}) synced a different set. This process uses the stored roles; restart it to use its own code.")]
    private static partial void LogNewerSync(ILogger logger, DateTimeOffset syncedStart, DateTimeOffset thisStart);
}
