namespace AdminKit;

/// <summary>
/// The built-in roles that a module permission is granted to. The built-in role SuperAdmin has
/// every registered permission, so it is not in this list.
/// </summary>
[Flags]
public enum AdminBuiltInRoles
{
    /// <summary>Only SuperAdmin and the roles that list the permission get it.</summary>
    None = 0,

    /// <summary>The built-in role Admin gets the permission.</summary>
    Admin = 1,

    /// <summary>The built-in role Manager gets the permission.</summary>
    Manager = 2,
}
