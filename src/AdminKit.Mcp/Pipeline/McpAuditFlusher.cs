using System.Data.Common;
using AdminKit.Audit;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AdminKit.Mcp.Pipeline;

/// <summary>
/// The count of successful audit writes of the pipeline (the immediate entries and the aggregates). The flusher
/// compares it between ticks: when the database took other writes, a bucket that still fails is a poison bucket.
/// </summary>
internal sealed class McpAuditHealth
{
    private long _successes;

    public long Successes => Interlocked.Read(ref _successes);

    public void Succeeded() => Interlocked.Increment(ref _successes);
}

/// <summary>Writes one aggregated entry in its own unit of work with <c>via = mcp</c>.</summary>
internal interface IMcpAuditSink
{
    Task WriteAsync(AdminActor actor, AdminAuditEntry entry, System.Net.IPAddress? ip, string correlationId, CancellationToken cancellationToken);
}

/// <summary>The <see cref="IMcpAuditSink"/> of the audit log.</summary>
internal sealed class McpAuditSink(AdminUnitOfWork unitOfWork, AdminAuditWriter writer) : IMcpAuditSink
{
    public Task WriteAsync(AdminActor actor, AdminAuditEntry entry, System.Net.IPAddress? ip, string correlationId, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(ct => writer.WriteAsync(actor, entry, ip, correlationId, attemptId: null, AdminAuditValues.ViaMcp, ct), cancellationToken);
}

/// <summary>
/// Writes the aggregated entries of <see cref="McpAuditBuffer"/> every 5 seconds, and every bucket (the current
/// minute too) when the host stops. Each bucket is written in its own unit of work. A database error keeps the
/// bucket for the next tick, with no limit on the tries, except a bucket that fails on
/// <see cref="PoisonTicks"/> ticks in which the database took other audit writes: it is dropped into the lost count. A
/// non-database error (a bug) drops only that bucket. The poison count is for each bucket, not for each tick
/// with other buckets: while the read gate is on, a refused read still writes its own entry, so the count goes
/// on and the gate opens without a restart once the bucket is dropped. A dropped bucket gives one
/// <c>adminkit_mcp.tool.read_lost</c> entry with the counts at the next tick that can write it.
/// </summary>
internal sealed partial class McpAuditFlusher(
    McpAuditBuffer buffer,
    McpCallLimits limits,
    McpRowBudget budget,
    IMcpAuditSink sink,
    McpAuditHealth health,
    TimeProvider time,
    ILogger<McpAuditFlusher> logger) : BackgroundService
{
    /// <summary>The tick interval.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>The ticks in which the database took other audit writes after which a failing bucket is dropped.</summary>
    public const int PoisonTicks = 3;

    private static readonly AdminActor System = AdminActor.System("mcp");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _successesAtLastTick;

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await FlushAsync(all: true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogStopFailed(logger, ex.GetType().Name);
        }

        var (calls, buckets) = buffer.Lost;
        var left = buffer.Count;
        if (calls > 0 || left > 0)
        {
            LogStopLost(logger, left, calls, buckets);
        }
    }

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// One tick: closes the minutes before now (every bucket when <paramref name="all"/>), writes each unwritten
    /// bucket on its own, then the lost count, then removes the idle limit and budget keys.
    /// </summary>
    internal async Task FlushAsync(bool all, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A bucket minute is closed when the minute ended: minute + 1 min <= now.
            var before = all ? DateTimeOffset.MaxValue : time.GetUtcNow() - TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1);
            var since = _successesAtLastTick;
            var written = 0;
            var failed = new List<McpAuditBucket>();
            foreach (var bucket in buffer.TakeClosed(before))
            {
                try
                {
                    await WriteAsync(bucket.Actor, bucket.Entry(), bucket, cancellationToken).ConfigureAwait(false);
                    buffer.Written(bucket);
                    health.Succeeded();
                    written++;
                }
                catch (Exception ex) when (IsDatabase(ex))
                {
                    failed.Add(bucket);
                    LogWriteFailed(logger, bucket.Key.Action, bucket.Key.Minute, ex.GetType().Name);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    buffer.Drop(bucket);
                    LogDropped(logger, bucket.Key.Action, bucket.Key.Minute, bucket.Calls, ex);
                }
            }

            // The database took another write since the last tick (an aggregate, or an immediate entry of a call,
            // also of a read that the gate refused): each failed bucket counts one poison tick.
            var databaseWorks = written > 0 || health.Successes > since;
            _successesAtLastTick = health.Successes;
            if (databaseWorks)
            {
                foreach (var bucket in failed)
                {
                    if (++bucket.FailedTicks >= PoisonTicks)
                    {
                        buffer.Drop(bucket);
                        LogPoisoned(logger, bucket.Key.Action, bucket.Key.Minute, bucket.Calls, PoisonTicks);
                    }
                }
            }

            await ReportLostAsync(cancellationToken).ConfigureAwait(false);
            limits.Cleanup();
            budget.Cleanup();
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await FlushAsync(all: false, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    LogTickFailed(logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stops; StopAsync writes the rest.
        }
    }

    private static bool IsDatabase(Exception ex) =>
        ex is DbException or DbUpdateException or TimeoutException or InvalidOperationException or OperationCanceledException;

    private async Task ReportLostAsync(CancellationToken cancellationToken)
    {
        var (calls, buckets) = buffer.Lost;
        if (buckets == 0)
        {
            return;
        }

        var entry = new AdminAuditEntry(McpAuditActions.ReadLost, McpAuditActions.ToolTarget, null, After: new McpLostAfter(calls, buckets))
        {
            Outcome = AdminAuditOutcome.Failed,
        };
        try
        {
            await WriteAsync(System, entry, null, cancellationToken).ConfigureAwait(false);
            buffer.LostReported(calls, buckets);
            health.Succeeded();
        }
        catch (Exception ex) when (IsDatabase(ex))
        {
            LogWriteFailed(logger, McpAuditActions.ReadLost, time.GetUtcNow(), ex.GetType().Name);
        }
    }

    private Task WriteAsync(AdminActor actor, AdminAuditEntry entry, McpAuditBucket? bucket, CancellationToken cancellationToken) =>
        sink.WriteAsync(actor, entry, bucket?.Ip, bucket?.CorrelationId ?? Guid.NewGuid().ToString("N"), cancellationToken);

    [LoggerMessage(EventId = 2511, Level = LogLevel.Warning, Message = "AdminKit could not write the MCP audit aggregate {Action} of {Minute} ({Error}). It tries again at the next tick.")]
    private static partial void LogWriteFailed(ILogger logger, string action, DateTimeOffset minute, string error);

    [LoggerMessage(EventId = 2512, Level = LogLevel.Error, Message = "AdminKit dropped the MCP audit aggregate {Action} of {Minute} with {Calls} calls after an error that is not a database error.")]
    private static partial void LogDropped(ILogger logger, string action, DateTimeOffset minute, int calls, Exception exception);

    [LoggerMessage(EventId = 2513, Level = LogLevel.Error, Message = "AdminKit dropped the MCP audit aggregate {Action} of {Minute} with {Calls} calls: it failed on {Ticks} ticks in which the database took other audit entries.")]
    private static partial void LogPoisoned(ILogger logger, string action, DateTimeOffset minute, int calls, int ticks);

    [LoggerMessage(EventId = 2514, Level = LogLevel.Error, Message = "The MCP audit flush tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2515, Level = LogLevel.Error, Message = "AdminKit could not write the MCP audit aggregates when the host stopped ({Error}).")]
    private static partial void LogStopFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 2516, Level = LogLevel.Error, Message = "The host stopped with {Buckets} MCP audit aggregates not written and {LostCalls} calls in {LostBuckets} dropped aggregates not reported. These read entries are lost.")]
    private static partial void LogStopLost(ILogger logger, int buckets, int lostCalls, int lostBuckets);
}
