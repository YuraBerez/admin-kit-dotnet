namespace AdminKit.Roles;

/// <summary>The validation and conflict errors of role management. The roles pages show them.</summary>
internal enum AdminRoleError
{
    /// <summary>No role with the ID.</summary>
    NotFound = 0,

    /// <summary>No admin with the ID.</summary>
    AdminNotFound = 1,

    /// <summary>E2: a built-in or code role cannot be edited or deleted.</summary>
    ReadOnly = 2,

    /// <summary>Only a code role that is no longer declared in code can be converted to custom.</summary>
    NotRemovedFromCode = 3,

    /// <summary>The role was changed by another admin (stale version).</summary>
    Concurrency = 4,

    /// <summary>E11: the name is empty.</summary>
    NameEmpty = 5,

    /// <summary>E11: the name is longer than 64 characters.</summary>
    NameTooLong = 6,

    /// <summary>E11: the name is a built-in role name or the name of a declared code role.</summary>
    NameReserved = 7,

    /// <summary>E11: another role has the name (case-insensitive).</summary>
    NameTaken = 8,

    /// <summary>E3: the permission is not registered.</summary>
    UnknownPermission = 9,

    /// <summary>E3: the permission is for SuperAdmin only.</summary>
    SuperAdminOnlyPermission = 10,

    /// <summary>E10: the role has assigned admins; <see cref="AdminRoleException.Count"/> has their number.</summary>
    Assigned = 11,

    /// <summary>E9: the change would leave no active admin with the SuperAdmin role.</summary>
    LastSuperAdmin = 12,
}

/// <summary>A role management call broke a validation or conflict rule. Nothing was written.</summary>
internal sealed class AdminRoleException : Exception
{
    public AdminRoleException()
    {
    }

    public AdminRoleException(string message)
        : base(message)
    {
    }

    public AdminRoleException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AdminRoleException(AdminRoleError error, string message, string? detail = null, int? count = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
        Detail = detail;
        Count = count;
    }

    public AdminRoleError Error { get; }

    /// <summary>The permission or name that broke the rule, when there is one.</summary>
    public string? Detail { get; }

    /// <summary>The number of assigned admins for <see cref="AdminRoleError.Assigned"/>.</summary>
    public int? Count { get; }
}
