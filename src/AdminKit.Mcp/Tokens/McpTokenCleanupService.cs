using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AdminKit.Mcp.Tokens;

/// <summary>
/// Deletes the token rows that ended more than <see cref="Retention"/> ago (expired or revoked): first
/// 5 minutes after start, then every 24 hours, as the audit retention job. The audit log keeps the
/// history of each token.
/// </summary>
internal sealed partial class McpTokenCleanupService(
    AdminDbContextFactory contexts,
    TimeProvider time,
    ILogger<McpTokenCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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

    /// <summary>One run; returns the number of deleted rows.</summary>
    internal async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow() - Retention;
        var db = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var deleted = await db.McpTokens.Where(t => t.ExpiresAt < cutoff || (t.RevokedAt != null && t.RevokedAt < cutoff))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            if (deleted > 0)
            {
                LogDeleted(logger, deleted);
            }

            return deleted;
        }
    }

    [LoggerMessage(EventId = 2404, Level = LogLevel.Information, Message = "AdminKit deleted {Count} ended MCP token rows.")]
    private static partial void LogDeleted(ILogger logger, int count);

    [LoggerMessage(EventId = 2405, Level = LogLevel.Error, Message = "The MCP token cleanup failed. It runs again in 24 hours.")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}
