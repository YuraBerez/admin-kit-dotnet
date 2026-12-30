using System.Text.Json;

namespace AdminKit.Entities;

/// <summary>The outcome of an entity write.</summary>
internal enum AdminEntityWriteStatus
{
    Succeeded = 0,

    /// <summary>The scope guard did not find the row (outside the base scope, deleted, or unknown).</summary>
    NotFound,

    /// <summary>A field or row check failed; <see cref="AdminEntityWriteResult.Errors"/> has the messages.</summary>
    Invalid,

    /// <summary>Another admin or process changed the row after the form loaded it (concurrency token).</summary>
    Conflict,

    /// <summary>Another row refers to the row (foreign key violation on delete).</summary>
    InUse,

    /// <summary>A unique index has the value already.</summary>
    Duplicate,

    /// <summary>A host handler refused the change; <see cref="AdminEntityWriteResult.Message"/> says why.</summary>
    Rejected,
}

/// <summary>
/// One write of the form: the key of the row (null on create), the typed values by field key (on
/// update only the changed fields), the concurrency token values that the form loaded, and the reason.
/// </summary>
internal sealed record AdminEntityWrite(string? Id, IReadOnlyDictionary<string, object?> Values, IReadOnlyList<object?>? Version, string? Reason);

/// <summary>The result of an entity write. The messages of <see cref="Errors"/> are for the form only; the audit gets the keys.</summary>
internal sealed class AdminEntityWriteResult
{
    private static readonly IReadOnlyDictionary<string, string> NoErrors = new Dictionary<string, string>(StringComparer.Ordinal);

    private AdminEntityWriteResult(AdminEntityWriteStatus status, string? id, IReadOnlyDictionary<string, string>? errors, object? auditAfter, string? message = null, IReadOnlyDictionary<string, string>? codes = null)
    {
        Status = status;
        Id = id;
        Errors = errors ?? NoErrors;
        ErrorCodes = codes ?? NoErrors;
        AuditAfter = auditAfter;
        Message = message;
    }

    /// <summary>
    /// The fixed code of each error of <see cref="Errors"/> that has one (<see cref="AdminEntityErrorCodes"/>), by the
    /// same key. A channel that must not show host text shows the code; an error without a code is <see cref="AdminEntityErrorCodes.Rule"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> ErrorCodes { get; }

    /// <summary>The message of a host handler (localized) for <see cref="AdminEntityWriteStatus.Rejected"/> or <see cref="AdminEntityWriteStatus.Conflict"/>, or null for the default text. Never audited.</summary>
    public string? Message { get; }

    public AdminEntityWriteStatus Status { get; }

    public bool Succeeded => Status == AdminEntityWriteStatus.Succeeded;

    /// <summary>The key of the row as invariant text (on success).</summary>
    public string? Id { get; }

    /// <summary>The messages by field key; an empty key, or a key that is not a field, is an error of the row.</summary>
    public IReadOnlyDictionary<string, string> Errors { get; }

    /// <summary>The <c>after</c> of the audit result entry.</summary>
    public object? AuditAfter { get; }

    public static AdminEntityWriteResult Success(string? id, object? auditAfter = null) => new(AdminEntityWriteStatus.Succeeded, id, null, auditAfter);

    public static AdminEntityWriteResult NotFound() => new(AdminEntityWriteStatus.NotFound, null, null, null);

    public static AdminEntityWriteResult Invalid(IReadOnlyDictionary<string, string> errors, IReadOnlyDictionary<string, string>? codes = null) => new(AdminEntityWriteStatus.Invalid, null, errors, null, codes: codes);

    public static AdminEntityWriteResult Conflict(string? message = null) => new(AdminEntityWriteStatus.Conflict, null, null, null, message);

    public static AdminEntityWriteResult Rejected(string message) => new(AdminEntityWriteStatus.Rejected, null, null, null, message);

    public static AdminEntityWriteResult InUse() => new(AdminEntityWriteStatus.InUse, null, null, null);

    public static AdminEntityWriteResult Duplicate() => new(AdminEntityWriteStatus.Duplicate, null, null, null);
}

/// <summary>The fixed codes of the field and row errors of a write (no host text).</summary>
internal static class AdminEntityErrorCodes
{
    public const string Required = "required";
    public const string TooLong = "too_long";
    public const string Precision = "precision";
    public const string Range = "range";
    public const string Pattern = "pattern";
    public const string NotValid = "not_valid";

    /// <summary>A value of a select field that is not one of its options.</summary>
    public const string NotAnOption = "not_an_option";

    /// <summary>A row rule (<c>e.Validate</c>, <see cref="System.ComponentModel.DataAnnotations.IValidatableObject"/>) or a handler error.</summary>
    public const string Rule = "rule";

    /// <summary>A foreign key value whose row does not exist (or is outside the scope of its target).</summary>
    public const string ReferenceNotFound = "reference_not_found";
}

/// <summary>
/// The audit of the entity writes (docs/plans/entity-crud.md, section 8). By default a shape holds
/// only the keys of the changed fields: <c>{ "changed": [keys] }</c>. A field with
/// <c>.AuditValues()</c> (never a sensitive member, start check E9) also stores its value in
/// <c>values</c>. A delete stores the row title only. Form messages are never audited.
/// </summary>
internal static class AdminEntityAudit
{
    public const string NotFound = "not_found";
    public const string Invalid = "invalid";
    public const string Conflict = "conflict";
    public const string InUse = "in_use";
    public const string Duplicate = "duplicate";
    public const string Rejected = "rejected";

    /// <summary>The entry of a write: action <c>entities.&lt;key&gt;.&lt;verb&gt;</c>, target type <c>entities.&lt;key&gt;</c>.</summary>
    public static AdminAuditEntry Entry(AdminEntity entity, string verb, string? id, object? before, string? reason)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new AdminAuditEntry(entity.Permission(verb), TargetType(entity), id, Before: before, Reason: reason);
    }

    public static string TargetType(AdminEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return AdminEntityCatalog.ModuleId + "." + entity.Key;
    }

    /// <summary>Maps a write result to the audit result: the after shape and the key of a new row, or the failure code.</summary>
    public static AdminAuditResult Result(AdminEntity entity, AdminEntityWriteResult result)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(result);
        return result.Status switch
        {
            AdminEntityWriteStatus.Succeeded => result.Id is { Length: > 0 } id ? AdminAuditResult.Created(id, result.AuditAfter) : AdminAuditResult.Succeeded(result.AuditAfter),
            AdminEntityWriteStatus.NotFound => AdminAuditResult.Failed(NotFound),
            AdminEntityWriteStatus.Invalid => AdminAuditResult.Failed(InvalidReason(entity, result)),
            AdminEntityWriteStatus.Conflict => AdminAuditResult.Failed(Conflict),
            AdminEntityWriteStatus.InUse => AdminAuditResult.Failed(InUse),
            AdminEntityWriteStatus.Rejected => AdminAuditResult.Failed(Rejected),
            _ => AdminAuditResult.Failed(Duplicate),
        };
    }

    /// <summary>
    /// <c>{ "changed": [keys] }</c> in field order, plus <c>{ "values": { key: value } }</c> for the
    /// changed fields with <c>.AuditValues()</c>.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="keys">The changed field keys.</param>
    /// <param name="value">The value to store for a field: the old value (before) or the new one (after).</param>
    /// <param name="values">False to store the keys only (the row could not be read).</param>
    public static Dictionary<string, object?> Shape(AdminEntity entity, IEnumerable<string> keys, Func<AdminEntityMember, object?> value, bool values = true)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(value);
        var set = keys.ToHashSet(StringComparer.Ordinal);
        var fields = entity.Fields.Where(f => set.Contains(f.Key)).ToList();
        var shape = new Dictionary<string, object?>(StringComparer.Ordinal) { ["changed"] = fields.Select(f => f.Key).ToList() };
        var stored = fields.Where(f => values && f.AuditValues && !f.Sensitive).ToDictionary(f => f.Key, f => Value(f, value(f)), StringComparer.Ordinal);
        if (stored.Count > 0)
        {
            shape["values"] = stored;
        }

        return shape;
    }

    /// <summary>The <c>before</c> of a delete: the row title only (no field names or values).</summary>
    public static Dictionary<string, object?> Deleted(string? title) =>
        new(StringComparer.Ordinal) { ["title"] = title };

    /// <summary>A value as the audit stores it: an enum by name, JSON text as JSON, other values as they are.</summary>
    public static object? Value(AdminEntityMember member, object? value)
    {
        ArgumentNullException.ThrowIfNull(member);
        switch (value)
        {
            case null:
                return null;
            case Enum e:
                return e.ToString();
            case JsonDocument document:
                return document.RootElement.Clone();
            case string text when member.Kind == AdminEntityKind.Json:
                try
                {
                    using var parsed = JsonDocument.Parse(text);
                    return parsed.RootElement.Clone();
                }
                catch (JsonException)
                {
                    return text;
                }

            default:
                return value;
        }
    }

    private static string InvalidReason(AdminEntity entity, AdminEntityWriteResult result)
    {
        var keys = result.Errors.Keys.Where(k => entity.Field(k) is not null).Order(StringComparer.Ordinal).ToList();
        return keys.Count == 0 ? Invalid : $"{Invalid} ({string.Join(", ", keys)})";
    }
}
