using AdminKit.Data;
using Microsoft.Extensions.Logging;

namespace AdminKit.Audit;

/// <summary>The <see cref="IAdminAuditLog"/> of a scope: the actor, IP and correlation ID come from <see cref="IAdminContext"/>.</summary>
internal sealed partial class AdminAuditLog(
    IAdminContext context,
    AdminAuditWriter writer,
    AdminUnitOfWork unitOfWork,
    ILogger<AdminAuditLog> logger) : IAdminAuditLog
{
    // IAdminContext does not carry the channel; the scope's own context does.
    private static string? ViaOf(IAdminContext context) => (context as Security.AdminContext)?.Via;

    public Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Outcome == AdminAuditOutcome.Attempted)
        {
            // Only the helper that also writes the result writes an attempted entry; an attempt
            // without a result would show as unknown forever.
            throw new ArgumentException("WriteAsync does not write an attempted entry. Use Succeeded or Failed.", nameof(entry));
        }

        return writer.WriteAsync(context.Actor, entry, context.RemoteIp, context.CorrelationId, attemptId: null, ViaOf(context), cancellationToken);
    }

    public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return WriteAroundAsync(entry, operation, _ => AdminAuditResult.Succeeded(entry.After), cancellationToken);
    }

    public async Task<T> WriteAroundAsync<T>(
        AdminAuditEntry entry,
        Func<CancellationToken, Task<T>> operation,
        Func<T, AdminAuditResult> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(result);
        if (unitOfWork.Current is not null)
        {
            throw new InvalidOperationException(
                "WriteAroundAsync commits the attempted entry before the call, so it cannot run inside IAdminUnitOfWork.ExecuteAsync. Call it outside the unit; use WriteAsync for a change in the unit.");
        }

        var actor = context.Actor;
        var ip = context.RemoteIp;
        var correlationId = context.CorrelationId;
        var via = ViaOf(context);
        var attempt = entry with { Outcome = AdminAuditOutcome.Attempted };
        var attemptId = await unitOfWork.ExecuteAsync(ct => writer.WriteAsync(actor, attempt, ip, correlationId, attemptId: null, via, ct), cancellationToken).ConfigureAwait(false);

        // The call ran or may have run from here on.
        T value;
        try
        {
            value = await operation(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await WriteResultAsync(entry with { Outcome = AdminAuditOutcome.Failed, After = null, Reason = ex.GetType().Name }).ConfigureAwait(false);
            throw;
        }

        // The call returned, so its side effect is done: a mapper error must not record a failure
        // or throw (the caller could repeat a call that is not idempotent). The outcome is not
        // known, so no result entry is written and the page shows the attempt as unknown.
        AdminAuditResult? mapped;
        try
        {
            mapped = result(value);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogMapperFailed(logger, entry.Action, attemptId, ex.GetType().Name, ex);
            return value;
        }

        if (mapped is null)
        {
            LogMapperFailed(logger, entry.Action, attemptId, "null", exception: null);
            return value;
        }

        await WriteResultAsync(entry with { Outcome = mapped.Outcome, After = mapped.After, Reason = mapped.Reason ?? entry.Reason, TargetId = entry.TargetId ?? mapped.TargetId }).ConfigureAwait(false);
        return value;

        // Not canceled with the caller's token: the call is done, so its result is recorded.
        async Task WriteResultAsync(AdminAuditEntry resultEntry)
        {
            try
            {
                await unitOfWork.ExecuteAsync(
                    ct => writer.WriteAsync(actor, resultEntry, ip, correlationId, attemptId, via, ct),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogResultNotWritten(logger, resultEntry.Action, attemptId, ex);
            }
        }
    }

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "AdminKit could not write the result entry of audit action '{Action}' (attempt {AttemptId}). The attempt shows as unknown.")]
    private static partial void LogResultNotWritten(ILogger logger, string action, long attemptId, Exception exception);

    [LoggerMessage(EventId = 8, Level = LogLevel.Error, Message = "The result mapper of audit action '{Action}' (attempt {AttemptId}) failed ({Failure}) after the call returned. No result entry is written; the attempt shows as unknown.")]
    private static partial void LogMapperFailed(ILogger logger, string action, long attemptId, string failure, Exception? exception);
}
