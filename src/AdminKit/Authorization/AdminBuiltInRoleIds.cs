namespace AdminKit.Authorization;

/// <summary>
/// The fixed IDs and names of the built-in roles. The migration seeds them; #4 uses the SuperAdmin
/// ID for <c>create-superadmin</c> and the setup token.
/// </summary>
internal static class AdminBuiltInRoleIds
{
    public static readonly Guid SuperAdmin = new("00000000-0000-0000-0000-000000000001");

    public static readonly Guid Admin = new("00000000-0000-0000-0000-000000000002");

    public static readonly Guid Manager = new("00000000-0000-0000-0000-000000000003");

    public const string SuperAdminName = "SuperAdmin";

    public const string AdminName = "Admin";

    public const string ManagerName = "Manager";
}
