using System.Data.Common;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Authorization;

/// <summary>The result of one code role sync.</summary>
/// <param name="Inserted">New code roles.</param>
/// <param name="Updated">Code roles with new permissions or a new name, or back in code.</param>
/// <param name="Removed">Code roles that are no longer declared and are now marked removed.</param>
/// <param name="Conflicts">Declared roles that were not applied, because a custom role has the name.</param>
internal sealed record AdminCodeRoleSyncResult(int Inserted, int Updated, int Removed, IReadOnlyList<string> Conflicts)
{
    public bool IsEmpty => Inserted == 0 && Updated == 0 && Removed == 0 && Conflicts.Count == 0;
}

/// <summary>Makes sure that the code roles are synced before their stored permissions count.</summary>
internal interface IAdminCodeRoleSync
{
    /// <summary>
    /// Runs the sync once per process. Returns false when it failed (logged); the next call tries
    /// again. Until it returns true, code roles give no permissions (fail closed).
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
/// In a rolling deploy an old instance that starts late can set the old permissions again until the
/// next new instance syncs (plan risk R10). Run <c>admin-kit migrate</c> as the deploy step.
/// </remarks>
internal sealed partial class AdminCodeRoleSync(
    IOptions<AdminKitOptions> options,
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory factory,
    AdminPermissionCache cache,
    TimeProvider time,
    ILogger<AdminCodeRoleSync> logger) : IAdminCodeRoleSync, IDisposable
{
    /// <summary>The actor of the sync in <c>updated_by</c>.</summary>
    public const string Actor = "system:role-sync";

    /// <summary>
    /// The key of the transaction-level advisory lock of the sync: the ASCII text "AdmnKitR" as a
    /// 64-bit integer. It never changes, so that every AdminKit version takes the same lock.
    /// </summary>
    internal const long LockKey = 0x41646D6E4B697452;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _synced;

    public async Task<bool> EnsureSyncedAsync(CancellationToken cancellationToken)
    {
        if (_synced)
        {
            return true;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_synced)
            {
                return true;
            }

            await RunAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException or InvalidOperationException or TimeoutException)
        {
            LogLazySyncFailed(logger, ex);
            return false;
        }
        finally
        {
            _gate.Release();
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
        LogSynced(logger, result.Inserted, result.Updated, result.Removed, result.Conflicts.Count);
        return result;
    }

    private async Task<AdminCodeRoleSyncResult> SyncInUnitAsync(CancellationToken cancellationToken)
    {
        var context = await factory.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", cancellationToken).ConfigureAwait(false);

            var declared = options.Value.CodeRoles;
            var declaredNames = declared.Select(r => r.NormalizedName).ToList();
            var rows = await context.Roles
                .Include(r => r.Permissions)
                .Where(r => r.Kind == AdminRoleKinds.Code || declaredNames.Contains(r.NormalizedName))
                .ToDictionaryAsync(r => r.NormalizedName, StringComparer.Ordinal, cancellationToken)
                .ConfigureAwait(false);

            var now = time.GetUtcNow();
            int inserted = 0, updated = 0, removed = 0;
            var conflicts = new List<string>();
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
                    updated++;
                }
            }

            // Decision Q2: a role that is no longer in code fails closed; its assignments stay.
            var declaredSet = declaredNames.ToHashSet(StringComparer.Ordinal);
            foreach (var row in rows.Values.Where(r => r.Kind == AdminRoleKinds.Code && r.CodeRemovedAt is null && !declaredSet.Contains(r.NormalizedName)))
            {
                row.Permissions.Clear();
                row.CodeRemovedAt = now;
                Touch(row, now);
                removed++;
                LogRemovedFromCode(logger, row.Name);
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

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

    [LoggerMessage(EventId = 33, Level = LogLevel.Error, Message = "AdminKit could not sync the code roles. They give no permissions until a later check syncs them.")]
    private static partial void LogLazySyncFailed(ILogger logger, Exception exception);
}
