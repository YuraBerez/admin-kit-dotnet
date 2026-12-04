namespace AdminKit;

/// <summary>
/// A field of a user type, declared at registration. The list columns, the filters, the edit form
/// and the start checks use it, with no store call.
/// </summary>
public sealed class AdminUserField
{
    /// <summary>
    /// The key: <c>^[a-z][a-z0-9_]*$</c>, at most 50 characters, unique in the user type. Reserved:
    /// <c>id</c>, <c>display_name</c>, <c>email</c>, <c>blocked</c>, <c>created_at</c>, <c>last_sign_in_at</c>.
    /// </summary>
    public required string Key { get; init; }

    /// <summary>A strings key or the text of the label.</summary>
    public required string Label { get; init; }

    /// <summary>The kind; it sets the value type.</summary>
    public required AdminUserFieldKind Kind { get; init; }

    /// <summary>True when the profile edit form can change it.</summary>
    public bool Editable { get; init; }

    /// <summary>True when the edit form needs a value.</summary>
    public bool Required { get; init; }

    /// <summary>True to show it as a column of the user list.</summary>
    public bool ShowInList { get; init; }

    /// <summary>True to show a filter for it. Only for <see cref="AdminUserFieldKind.Text"/>, <see cref="AdminUserFieldKind.Boolean"/> and <see cref="AdminUserFieldKind.Choice"/>.</summary>
    public bool Filterable { get; init; }

    /// <summary>True when the list can sort by it.</summary>
    public bool Sortable { get; init; }

    /// <summary>Text kinds: the maximum length, 1 to 4,000. Null gives 200.</summary>
    public int? MaxLength { get; init; }

    /// <summary>Text kinds: a .NET regular expression that a value must match. It is checked with a 100 ms timeout and must compile when the host starts.</summary>
    public string? Pattern { get; init; }

    /// <summary><see cref="AdminUserFieldKind.WholeNumber"/>, <see cref="AdminUserFieldKind.DecimalNumber"/>, <see cref="AdminUserFieldKind.Date"/>, <see cref="AdminUserFieldKind.DateTime"/>: the inclusive lower limit, of the value type of the kind.</summary>
    public object? Min { get; init; }

    /// <summary>The inclusive upper limit, of the value type of the kind (see <see cref="Min"/>).</summary>
    public object? Max { get; init; }

    /// <summary><see cref="AdminUserFieldKind.Choice"/>: the allowed values (at least one; values unique).</summary>
    public IReadOnlyList<AdminUserChoice> Choices { get; init; } = [];

    /// <summary>
    /// True: the audit stores the old and the new value of this field. False (default): the audit
    /// stores only that the field changed. Set it only for a field that holds no personal data.
    /// </summary>
    public bool AuditValues { get; init; }
}
