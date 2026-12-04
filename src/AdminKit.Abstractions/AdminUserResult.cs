namespace AdminKit;

/// <summary>Why a user store refused a write.</summary>
public enum AdminUserError
{
    /// <summary>No error.</summary>
    None = 0,

    /// <summary>No user of this type has this ID.</summary>
    NotFound = 1,

    /// <summary>The store refused a value; <see cref="AdminUserResult.FieldErrors"/> can name the fields.</summary>
    Invalid = 2,

    /// <summary>A conflict, for example the email is in use, a stale version, or the user is already blocked.</summary>
    Conflict = 3,

    /// <summary>A business rule refused the change; <see cref="AdminUserResult.Message"/> says why.</summary>
    Rejected = 4,
}

/// <summary>The result of a user store write.</summary>
public sealed class AdminUserResult
{
    private static readonly IReadOnlyDictionary<string, string> NoFieldErrors = new Dictionary<string, string>();

    private AdminUserResult(AdminUserError error, string? message, IReadOnlyDictionary<string, string>? fieldErrors)
    {
        Error = error;
        Message = message;
        FieldErrors = fieldErrors ?? NoFieldErrors;
    }

    /// <summary>True when the write was done.</summary>
    public bool Succeeded => Error == AdminUserError.None;

    /// <summary>The error, or <see cref="AdminUserError.None"/>.</summary>
    public AdminUserError Error { get; }

    /// <summary>A strings key or text shown to the admin, or null for the default text of the error. It is not audited (it can hold personal data).</summary>
    public string? Message { get; }

    /// <summary>Messages by field key, for <see cref="AdminUserError.Invalid"/>.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; }

    /// <summary>The write was done.</summary>
    /// <returns>A success.</returns>
    public static AdminUserResult Success() => new(AdminUserError.None, null, null);

    /// <summary>No user of this type has this ID.</summary>
    /// <returns>A failure.</returns>
    public static AdminUserResult NotFound() => new(AdminUserError.NotFound, null, null);

    /// <summary>The store refused values.</summary>
    /// <param name="fieldErrors">Messages by field key.</param>
    /// <param name="message">A general message, or null.</param>
    /// <returns>A failure.</returns>
    public static AdminUserResult Invalid(IReadOnlyDictionary<string, string> fieldErrors, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(fieldErrors);
        return new(AdminUserError.Invalid, message, new Dictionary<string, string>(fieldErrors, StringComparer.Ordinal));
    }

    /// <summary>A conflict.</summary>
    /// <param name="message">A message, or null for the default text.</param>
    /// <returns>A failure.</returns>
    public static AdminUserResult Conflict(string? message = null) => new(AdminUserError.Conflict, message, null);

    /// <summary>A business rule refused the change.</summary>
    /// <param name="message">Why.</param>
    /// <returns>A failure.</returns>
    public static AdminUserResult Rejected(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new(AdminUserError.Rejected, message, null);
    }
}
