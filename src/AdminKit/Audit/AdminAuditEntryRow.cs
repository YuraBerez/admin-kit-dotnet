using System.Net;

namespace AdminKit.Audit;

/// <summary>
/// A row of <c>admin.audit_entries</c>. The table is append-only: the guard triggers block
/// <c>UPDATE</c>, <c>TRUNCATE</c> and the <c>DELETE</c> of a row younger than 90 days, and they set
/// <see cref="OccurredAt"/> from the database clock.
/// </summary>
internal sealed class AdminAuditEntryRow
{
    public const string TableName = "audit_entries";

    public const int ActorMaxLength = 200;
    public const int ActionMaxLength = 100;
    public const int ModuleMaxLength = 50;
    public const int TargetTypeMaxLength = 100;
    public const int TargetIdMaxLength = 200;
    public const int ReasonMaxLength = 1000;
    public const int CorrelationIdMaxLength = 100;
    public const int ViaMaxLength = 20;

    /// <summary>Set by the database (identity, <c>GENERATED ALWAYS</c>); the order of the log.</summary>
    public long Id { get; set; }

    /// <summary>Set by the insert trigger to <c>now()</c>; a value from the writer is replaced.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary><c>admin</c>, <c>system</c> or <c>anonymous</c>.</summary>
    public required string ActorKind { get; set; }

    public required string ActorId { get; set; }

    public required string ActorName { get; set; }

    public IPAddress? Ip { get; set; }

    public required string Action { get; set; }

    /// <summary>The first segment of <see cref="Action"/>.</summary>
    public required string Module { get; set; }

    public required string TargetType { get; set; }

    public string? TargetId { get; set; }

    /// <summary><c>succeeded</c>, <c>failed</c> or <c>attempted</c>.</summary>
    public required string Outcome { get; set; }

    /// <summary>In a result entry: the <see cref="Id"/> of its <c>attempted</c> entry.</summary>
    public long? AttemptId { get; set; }

    /// <summary>Redacted JSON, stored as <c>jsonb</c>.</summary>
    public string? Before { get; set; }

    /// <summary>Redacted JSON, stored as <c>jsonb</c>.</summary>
    public string? After { get; set; }

    public string? Reason { get; set; }

    public required string CorrelationId { get; set; }

    /// <summary>The channel that caused the entry: <c>mcp</c> for an MCP call; null for the admin UI (and for entries from before the column existed).</summary>
    public string? Via { get; set; }
}

/// <summary>The stored values of <c>actor_kind</c> and <c>outcome</c>.</summary>
internal static class AdminAuditValues
{
    public const string ActorAdmin = "admin";
    public const string ActorSystem = "system";
    public const string ActorAnonymous = "anonymous";

    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Attempted = "attempted";

    /// <summary>The <c>via</c> value of an entry that an MCP call causes.</summary>
    public const string ViaMcp = "mcp";

    /// <summary>True for a channel value that the audit log stores: today only <see cref="ViaMcp"/> (the one place of the allow-list).</summary>
    public static bool IsKnownVia(string? via) => string.Equals(via, ViaMcp, StringComparison.Ordinal);

    /// <summary>The action rule of the check constraint and of the writer: two to four segments.</summary>
    public const string ActionPattern = "^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*){1,3}$";

    public static string Of(AdminActorKind kind) => kind switch
    {
        AdminActorKind.Admin => ActorAdmin,
        AdminActorKind.System => ActorSystem,
        _ => ActorAnonymous,
    };

    public static string Of(AdminAuditOutcome outcome) => outcome switch
    {
        AdminAuditOutcome.Succeeded => Succeeded,
        AdminAuditOutcome.Failed => Failed,
        AdminAuditOutcome.Attempted => Attempted,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown audit outcome."),
    };
}
