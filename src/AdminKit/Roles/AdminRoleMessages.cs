using Microsoft.Extensions.Localization;

namespace AdminKit.Roles;

/// <summary>The texts of <see cref="AdminRoleError"/> in <c>AdminKitStrings.resx</c>, for the roles pages.</summary>
internal static class AdminRoleMessages
{
    /// <summary>The resource key of <paramref name="error"/>: <c>RoleError</c> and the name of the code.</summary>
    public static string Key(AdminRoleError error) => "RoleError" + error;

    /// <summary>The text of <paramref name="exception"/>, with its detail or count where the text has a place for it.</summary>
    public static string For(IStringLocalizer localizer, AdminRoleException exception)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(exception);
        object argument = exception.Error == AdminRoleError.Assigned ? exception.Count ?? 0 : exception.Detail ?? string.Empty;
        return localizer[Key(exception.Error), argument].Value;
    }
}
