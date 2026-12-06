namespace AdminKit;

/// <summary>
/// The errors of a custom check of a host entity row, for example the callback of
/// <c>AdminEntityOptions&lt;TEntity&gt;.Validate</c>. AdminKit shows an error on the field with the
/// key, or above the form when the key is empty or is not a field. A message is a strings key or
/// text; AdminKit never writes it to the audit log.
/// </summary>
public sealed class AdminEntityValidation
{
    private readonly List<KeyValuePair<string, string>> _errors = [];

    /// <summary>True when no error was added.</summary>
    public bool IsValid => _errors.Count == 0;

    /// <summary>The errors in the order of the calls: the field key (or empty) and the message.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Errors => _errors;

    /// <summary>Adds an error.</summary>
    /// <param name="key">The field key (for example <c>price</c>), or an empty string for an error of the row.</param>
    /// <param name="message">A strings key or the text of the message.</param>
    public void Add(string key, string message)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        _errors.Add(new KeyValuePair<string, string>(key, message));
    }
}
