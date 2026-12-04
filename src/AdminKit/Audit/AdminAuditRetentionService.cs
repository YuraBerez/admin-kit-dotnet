using System.Data.Common;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AdminKit.Audit;

/// <summary>
/// Deletes audit entries older than <see cref="AdminAuditOptions.RetentionDays"/>: first 5 minutes
/// after start, then every 24 hours. It runs as the runtime role; the delete trigger refuses an
/// entry newer than 90 days. Each batch deletes at most <see cref="BatchSize"/> rows and writes its
/// <c>audit.retention</c> entry in the same unit of work, so a stop or a crash between batches
/// leaves no deletion without its entry. One instance runs at a time (an advisory lock).
/// </summary>
internal sealed partial class AdminAuditRetentionService(
    IOptions<AdminKitOptions> options,
    AdminKitDataSource dataSource,
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    AdminAuditWriter writer,
    TimeProvider time,
    ILogger<AdminAuditRetentionService> logger) : BackgroundService
{
    public const string Action = "audit.retention";

    public const string Target = "audit";

    public const int BatchSize = 5000;

    /// <summary>The key of the session advisory lock ("ADMKAUDT").</summary>
    public const long LockKey = 0x41444D4B41554454;

    public static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>The pause between two batches, so a large backlog does not keep the database busy.</summary>
    public static readonly TimeSpan BatchPause = TimeSpan.FromMilliseconds(200);

    private const string GuardReason = "guard";

    private const string TryLockSql = "SELECT pg_try_advisory_lock(@key)";

    private const string UnlockSql = "SELECT pg_advisory_unlock(@key)";

    private static readonly AdminActor Actor = AdminActor.System("audit-retention");

    /// <summary>For tests: called after each batch commits, with the number of deleted rows.</summary>
    internal Action<int>? BatchCommitted { get; set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Audit.RetentionDays is null)
        {
            return;
        }

        var delay = FirstDelay;
        while (true)
        {
            try
            {
                await Task.Delay(delay, time, stoppingToken).ConfigureAwait(false);
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogRunFailed(logger, ex);
            }

            delay = Interval;
        }
    }

    /// <summary>One run. Returns false when retention is off or another instance holds the lock.</summary>
    internal async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        if (options.Value.Audit.RetentionDays is not int configured)
        {
            return false;
        }

        // The trigger holds the floor in the database; the job holds it too, so a value that got
        // past the validator never makes every batch fail.
        var days = Math.Max(configured, AdminAuditOptions.MinimumRetentionDays);
        var connection = await dataSource.DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            if (!await ScalarAsync(connection, TryLockSql, cancellationToken).ConfigureAwait(false))
            {
                LogSkipped(logger);
                return false;
            }

            try
            {
                await DeleteBatchesAsync(days, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // A session lock stays on the pooled connection until it is released.
                await ScalarAsync(connection, UnlockSql, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return true;
    }

    private async Task DeleteBatchesAsync(int days, CancellationToken cancellationToken)
    {
        var correlationId = AdminAuditRequest.CorrelationId();
        var total = 0L;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int deleted;
            try
            {
                deleted = await unitOfWork.ExecuteAsync(ct => DeleteBatchAsync(days, correlationId, ct), cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                // The delete trigger (or a missing DELETE right) refused the batch: a clock or a
                // configuration problem. The batch rolled back; the run stops.
                LogGuard(logger, days, ex);
                await WriteGuardFailureAsync(days, correlationId).ConfigureAwait(false);
                return;
            }

            BatchCommitted?.Invoke(deleted);
            total += deleted;
            if (deleted < BatchSize)
            {
                LogCompleted(logger, total, days);
                return;
            }

            await Task.Delay(BatchPause, time, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<int> DeleteBatchAsync(int days, string correlationId, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // now() is the transaction start: the cutoff in the entry is the one of the delete.
            var cutoff = await context.Database
                .SqlQuery<DateTimeOffset>($"SELECT now() - make_interval(days => {days}) AS \"Value\"")
                .SingleAsync(cancellationToken).ConfigureAwait(false);
            var deleted = await context.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM admin.audit_entries
                WHERE id IN (SELECT id FROM admin.audit_entries WHERE occurred_at < {cutoff} ORDER BY id LIMIT {BatchSize})
                """,
                cancellationToken).ConfigureAwait(false);

            if (deleted > 0)
            {
                var entry = new AdminAuditEntry(Action, Target, TargetId: null, After: new { deleted, cutoff, olderThanDays = days });
                await writer.WriteAsync(Actor, entry, ip: null, correlationId, cancellationToken).ConfigureAwait(false);
            }

            return deleted;
        }
    }

    private async Task WriteGuardFailureAsync(int days, string correlationId)
    {
        try
        {
            var entry = new AdminAuditEntry(Action, Target, TargetId: null, After: new { olderThanDays = days }, Reason: GuardReason)
            {
                Outcome = AdminAuditOutcome.Failed,
            };
            await unitOfWork.ExecuteAsync(ct => writer.WriteAsync(Actor, entry, ip: null, correlationId, ct), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogRunFailed(logger, ex);
        }
    }

    private static async Task<bool> ScalarAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = sql;
            command.Parameters.Add(new NpgsqlParameter("key", LockKey));
            return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }
    }

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "AdminKit audit retention skipped: another instance runs it.")]
    private static partial void LogSkipped(ILogger logger);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "AdminKit audit retention deleted {Count} entries older than {Days} days.")]
    private static partial void LogCompleted(ILogger logger, long count, int days);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "AdminKit audit retention ({Days} days) was refused by the database guard. Check the database clock and the setting; the run stopped.")]
    private static partial void LogGuard(ILogger logger, int days, Exception exception);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "The AdminKit audit retention run failed.")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}
