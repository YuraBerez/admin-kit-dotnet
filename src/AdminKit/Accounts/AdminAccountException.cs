using Microsoft.Extensions.Localization;

namespace AdminKit.Accounts;

/// <summary>The validation and conflict errors of admin management. The admin pages show them.</summary>
internal enum AdminAccountError
{
    /// <summary>No admin with the ID.</summary>
    NotFound = 0,

    /// <summary>A6: the admin was changed by another admin (stale version).</summary>
    Concurrency = 1,

    /// <summary>A2: an admin cannot deactivate or delete the own account.</summary>
    Self = 2,

    /// <summary>A1 (E9): the change would leave no active admin with the SuperAdmin role.</summary>
    LastSuperAdmin = 3,

    /// <summary>The email is not a valid address.</summary>
    EmailInvalid = 4,

    /// <summary>An admin with the email exists.</summary>
    EmailTaken = 5,

    /// <summary>No open invitation with the ID (accepted, revoked or not there).</summary>
    InvitationNotFound = 6,

    /// <summary>No active session with the ID (ended, expired or not there).</summary>
    SessionNotFound = 7,

    /// <summary>The caller's own current session cannot be ended from the sessions list.</summary>
    CurrentSession = 8,
}

/// <summary>An admin management call broke a validation or conflict rule. Nothing was written.</summary>
internal sealed class AdminAccountException : Exception
{
    public AdminAccountException()
    {
    }

    public AdminAccountException(string message)
        : base(message)
    {
    }

    public AdminAccountException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AdminAccountException(AdminAccountError error, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    public AdminAccountError Error { get; }
}

/// <summary>The texts of the account errors and password rules in <c>AdminKitStrings.resx</c>.</summary>
internal static class AdminAccountMessages
{
    /// <summary>The resource key of <paramref name="error"/>: <c>AccountError</c> and the name of the code.</summary>
    public static string Key(AdminAccountError error) => "AccountError" + error;

    /// <summary>The resource key of a password rule: <c>PasswordProblem</c> and the name of the rule.</summary>
    public static string Key(Auth.AdminPasswordProblem problem) => "PasswordProblem" + problem;

    public static string For(IStringLocalizer localizer, AdminAccountException exception)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(exception);
        return localizer[Key(exception.Error)].Value;
    }

    /// <summary>The text of a password rule, with the minimum or maximum length where the text has a place for it.</summary>
    public static string For(IStringLocalizer localizer, Auth.AdminPasswordProblem problem, int minLength)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var length = problem == Auth.AdminPasswordProblem.TooLong ? Auth.AdminPasswordPolicy.MaxLength : minLength;
        return localizer[Key(problem), length].Value;
    }
}
