namespace AdminKit;

/// <summary>Why an <see cref="IAdminEntityHandler{TEntity}"/> did not write.</summary>
public enum AdminEntityError
{
    /// <summary>No error.</summary>
    None = 0,

    /// <summary>The row does not exist (any more).</summary>
    NotFound = 1,

    /// <summary>The handler refused values; <see cref="AdminEntityResult.FieldErrors"/> can name the fields.</summary>
    Invalid = 2,

    /// <summary>Another writer changed the row after the form loaded it.</summary>
    Conflict = 3,

    /// <summary>A business rule refused the change; <see cref="AdminEntityResult.Message"/> says why.</summary>
    Rejected = 4,
}

/// <summary>The result of an <see cref="IAdminEntityHandler{TEntity}"/> call.</summary>
public sealed class AdminEntityResult
{
    private static readonly IReadOnlyDictionary<string, string> NoFieldErrors = new Dictionary<string, string>();

    private AdminEntityResult(AdminEntityError error, string? id, string? message, IReadOnlyDictionary<string, string>? fieldErrors)
    {
        Error = error;
        Id = id;
        Message = message;
        FieldErrors = fieldErrors ?? NoFieldErrors;
    }

    /// <summary>True when the write was done.</summary>
    public bool Succeeded => Error == AdminEntityError.None;

    /// <summary>The error, or <see cref="AdminEntityError.None"/>.</summary>
    public AdminEntityError Error { get; }

    /// <summary>The key of the row as invariant text on success, or null.</summary>
    public string? Id { get; }

    /// <summary>A strings key or text that the form shows, or null for the default text. It is not audited (it can hold personal data).</summary>
    public string? Message { get; }

    /// <summary>Messages (strings keys or text) by field key, for <see cref="AdminEntityError.Invalid"/>. A key that is not a field shows above the form. Only the keys are audited.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; }

    /// <summary>The write was done.</summary>
    /// <param name="id">The key of the row as invariant text (a <see cref="Guid"/> in the format <c>D</c>). Required for a create, so the form can open the new row and the audit can name it; null for an update or a delete keeps the key of the change.</param>
    /// <returns>A success.</returns>
    public static AdminEntityResult Success(string? id = null) => new(AdminEntityError.None, id, null, null);

    /// <summary>The row does not exist.</summary>
    /// <returns>A failure.</returns>
    public static AdminEntityResult NotFound() => new(AdminEntityError.NotFound, null, null, null);

    /// <summary>The handler refused values.</summary>
    /// <param name="fieldErrors">Messages by field key.</param>
    /// <param name="message">A message of the row, or null.</param>
    /// <returns>A failure.</returns>
    public static AdminEntityResult Invalid(IReadOnlyDictionary<string, string> fieldErrors, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(fieldErrors);
        return new(AdminEntityError.Invalid, null, message, new Dictionary<string, string>(fieldErrors, StringComparer.Ordinal));
    }

    /// <summary>Another writer changed the row.</summary>
    /// <param name="message">A message, or null for the default text.</param>
    /// <returns>A failure.</returns>
    public static AdminEntityResult Conflict(string? message = null) => new(AdminEntityError.Conflict, null, message, null);

    /// <summary>A business rule refused the change.</summary>
    /// <param name="message">Why: a strings key or text.</param>
    /// <returns>A failure.</returns>
    public static AdminEntityResult Rejected(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new(AdminEntityError.Rejected, null, message, null);
    }
}
