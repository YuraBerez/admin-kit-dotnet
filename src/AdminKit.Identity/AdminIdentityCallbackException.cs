namespace AdminKit;

/// <summary>
/// A host callback of an Identity user type threw. The store throws this exception in place of
/// the original one: it has no inner exception, no text of the host exception and no
/// <see cref="Exception.Data"/>, because that text can hold a token or a link with a token.
/// AdminKit logs and audits it as a store failure. A host that needs the original exception logs
/// it inside its own callback (without the token).
/// </summary>
public sealed class AdminIdentityCallbackException : Exception
{
    internal AdminIdentityCallbackException(string callbackName, string innerExceptionType)
        : base($"The host callback '{callbackName}' threw {innerExceptionType}.")
    {
        CallbackName = callbackName;
        InnerExceptionType = innerExceptionType;
    }

    /// <summary>
    /// The callback that threw: <c>SendEmailChangeConfirmation</c>, <c>NotifyOldEmail</c>,
    /// <c>SendPasswordReset</c> or <c>OnBlockChanged</c>.
    /// </summary>
    public string CallbackName { get; }

    /// <summary>The full type name of the exception that the callback threw.</summary>
    public string InnerExceptionType { get; }
}
