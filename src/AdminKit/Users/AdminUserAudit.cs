namespace AdminKit.Users;

/// <summary>
/// The audit of the user writes (docs/plans/users.md, sections 8 and 10): the result mapper and
/// the <c>before</c> and <c>after</c> shapes. A shape holds field keys and the values of fields
/// with <see cref="AdminUserField.AuditValues"/> only, never an email address, and the result never
/// holds the store message (both can be personal data).
/// </summary>
internal static class AdminUserAudit
{
    public const string NotFound = "not_found";
    public const string Invalid = "invalid";
    public const string Conflict = "conflict";
    public const string Rejected = "rejected";

    /// <summary>
    /// Maps a store result to the audit result: a success with <paramref name="after"/>, or a
    /// failure with the error code. <c>invalid</c> names the declared fields of the store's field
    /// errors (keys only, sorted); other keys are dropped.
    /// </summary>
    public static AdminAuditResult Result(AdminUserType type, AdminUserResult result, object? after)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(result);
        return result.Error switch
        {
            AdminUserError.None => AdminAuditResult.Succeeded(after),
            AdminUserError.NotFound => AdminAuditResult.Failed(NotFound),
            AdminUserError.Invalid => AdminAuditResult.Failed(InvalidReason(type, result)),
            AdminUserError.Conflict => AdminAuditResult.Failed(Conflict),
            _ => AdminAuditResult.Failed(Rejected),
        };
    }

    /// <summary><c>{ "changed": [keys] }</c> plus <c>{ "values": { key: value } }</c> for the changed fields with <see cref="AdminUserField.AuditValues"/>.</summary>
    /// <param name="type">The user type.</param>
    /// <param name="changes">The changed fields by key, in field order.</param>
    /// <param name="value">The value to store for a key: the old value (before) or the new one (after).</param>
    public static Dictionary<string, object?> Profile(AdminUserType type, IReadOnlyDictionary<string, object?> changes, Func<string, object?> value)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(value);
        var keys = type.Fields.Where(f => changes.ContainsKey(f.Key)).Select(f => f.Key).ToList();
        var shape = new Dictionary<string, object?>(StringComparer.Ordinal) { ["changed"] = keys };
        var values = type.Fields.Where(f => f.AuditValues && changes.ContainsKey(f.Key)).ToDictionary(f => f.Key, f => value(f.Key), StringComparer.Ordinal);
        if (values.Count > 0)
        {
            shape["values"] = values;
        }

        return shape;
    }

    /// <summary>The <c>after</c> of a requested email change: no address, only that it waits for the user and if the old address is told.</summary>
    public static Dictionary<string, object?> EmailChange(AdminUserType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["pendingConfirmation"] = true,
            ["oldAddressNotified"] = type.NotifiesOldEmail,
        };
    }

    private static string InvalidReason(AdminUserType type, AdminUserResult result)
    {
        var fields = result.FieldErrors.Keys.Where(k => type.Field(k) is not null).Order(StringComparer.Ordinal).ToList();
        return fields.Count == 0 ? Invalid : $"{Invalid} ({string.Join(", ", fields)})";
    }
}
