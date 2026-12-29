using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.RegularExpressions;
using AdminKit.Data;
using Microsoft.Extensions.Logging;

namespace AdminKit.Audit;

/// <summary>
/// Validates, redacts and inserts audit entries in the active unit of work. The entry commits or
/// rolls back with the change; a failed insert throws, so the unit rolls back the change too.
/// </summary>
internal sealed partial class AdminAuditWriter(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    ILogger<AdminAuditWriter> logger)
{
    private const string Ellipsis = "…";

    /// <summary>Inserts the entry in the current unit and returns its database ID.</summary>
    /// <exception cref="InvalidOperationException">No unit of work is active.</exception>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    public Task<long> WriteAsync(AdminActor actor, AdminAuditEntry entry, IPAddress? ip, string correlationId, CancellationToken cancellationToken) =>
        WriteAsync(actor, entry, ip, correlationId, attemptId: null, cancellationToken);

    /// <summary>Inserts the entry in the current unit, as the result of the attempted entry <paramref name="attemptId"/>, and returns its database ID.</summary>
    /// <exception cref="InvalidOperationException">No unit of work is active.</exception>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    public Task<long> WriteAsync(AdminActor actor, AdminAuditEntry entry, IPAddress? ip, string correlationId, long? attemptId, CancellationToken cancellationToken) =>
        WriteAsync(actor, entry, ip, correlationId, attemptId, via: null, cancellationToken);

    /// <summary>Inserts the entry in the current unit, as the result of <paramref name="attemptId"/> when set, with the channel <paramref name="via"/>, and returns its database ID.</summary>
    /// <exception cref="InvalidOperationException">No unit of work is active.</exception>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    public async Task<long> WriteAsync(AdminActor actor, AdminAuditEntry entry, IPAddress? ip, string correlationId, long? attemptId, string? via, CancellationToken cancellationToken)
    {
        if (unitOfWork.Current is null)
        {
            throw new InvalidOperationException(
                "An audit entry is written in the unit of work of its change. Call it inside IAdminUnitOfWork.ExecuteAsync.");
        }

        var row = CreateRow(actor, entry, ip, correlationId, via);
        row.AttemptId = attemptId;
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            context.AuditEntries.Add(row);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return row.Id;
    }

    /// <summary>The validated and redacted row, without the database values (ID and time).</summary>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    internal AdminAuditEntryRow CreateRow(AdminActor actor, AdminAuditEntry entry, IPAddress? ip, string correlationId, string? via = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(correlationId);

        var action = entry.Action;
        if (action is null || action.Length > AdminAuditEntryRow.ActionMaxLength || !ActionRule().IsMatch(action))
        {
            throw new ArgumentException(
                $"The audit action '{action}' is not valid. Use two to four lower-case segments joined by dots, for example 'orders.refund', at most {AdminAuditEntryRow.ActionMaxLength} characters.",
                nameof(entry));
        }

        var module = action[..action.IndexOf('.', StringComparison.Ordinal)];
        Require(module.Length <= AdminAuditEntryRow.ModuleMaxLength, $"The module (first segment) of '{action}' is longer than {AdminAuditEntryRow.ModuleMaxLength} characters.");
        Require(!string.IsNullOrWhiteSpace(entry.TargetType) && entry.TargetType.Length <= AdminAuditEntryRow.TargetTypeMaxLength,
            $"The audit target type must have 1 to {AdminAuditEntryRow.TargetTypeMaxLength} characters.");
        Require(entry.TargetId is null || entry.TargetId.Length <= AdminAuditEntryRow.TargetIdMaxLength,
            $"The audit target ID is longer than {AdminAuditEntryRow.TargetIdMaxLength} characters.");
        Require(!string.IsNullOrEmpty(actor.Id) && actor.Id.Length <= AdminAuditEntryRow.ActorMaxLength,
            $"The actor ID must have 1 to {AdminAuditEntryRow.ActorMaxLength} characters.");

        Require(via is null || (via.Length is > 0 and <= AdminAuditEntryRow.ViaMaxLength), $"The audit via value must have 1 to {AdminAuditEntryRow.ViaMaxLength} characters.");

        return new AdminAuditEntryRow
        {
            ActorKind = AdminAuditValues.Of(actor.Kind),
            ActorId = actor.Id,
            ActorName = Cut(string.IsNullOrEmpty(actor.DisplayName) ? actor.Id : actor.DisplayName, AdminAuditEntryRow.ActorMaxLength),
            // A dual-mode listener gives an IPv4 client as ::ffff:a.b.c.d; store the IPv4 form (as the
            // access filter and the rate limiter compare it), so the page filter finds it.
            Ip = ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip,
            Action = action,
            Module = module,
            TargetType = entry.TargetType,
            TargetId = entry.TargetId,
            Outcome = AdminAuditValues.Of(entry.Outcome),
            Before = Json(entry.Before, action, "before"),
            After = Json(entry.After, action, "after"),
            Reason = entry.Reason is null ? null : Cut(entry.Reason, AdminAuditEntryRow.ReasonMaxLength),
            CorrelationId = Cut(correlationId, AdminAuditEntryRow.CorrelationIdMaxLength),
            Via = via,
        };
    }

    // .NET "$" also matches before a final line feed; "\z" does not, as PostgreSQL's "$".
    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*){1,3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ActionRule();

    private static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition)
        {
            throw new ArgumentException(message);
        }
    }

    private static string Cut(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - Ellipsis.Length), Ellipsis);

    private string? Json(object? value, string action, string field)
    {
        var json = AdminAuditRedactor.ToJson(value, out var error);
        if (error is not null)
        {
            LogSerializationFailed(logger, field, action, error.GetType().Name);
        }

        return json;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "AdminKit could not serialize the '{Field}' value of audit action '{Action}' ({ExceptionType}). The entry stores the type name only.")]
    private static partial void LogSerializationFailed(ILogger logger, string field, string action, string exceptionType);
}
