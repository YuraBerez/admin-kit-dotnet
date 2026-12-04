using Microsoft.AspNetCore.Authorization;

namespace AdminKit.Authorization;

/// <summary>
/// The page serves every user type from one route with the parameter <c>{type}</c>, and needs the
/// permission <c>users.&lt;type&gt;.&lt;verb&gt;</c> of the type in the route. Internal: only AdminKit
/// pages can use it. The endpoint needs a signed-in admin (as <see cref="AdminAnyAdminAttribute"/>);
/// the route view checks the type permission before the page renders, and without route values
/// the check denies (<see cref="AdminPageAccess.UserType"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
internal sealed class AdminUserTypePermissionAttribute : AuthorizeAttribute
{
    public AdminUserTypePermissionAttribute(string verb)
        : base(AdminKitSchemeName.Value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        Verb = verb;
        AuthenticationSchemes = AdminKitSchemeName.Value;
    }

    /// <summary>The last segment of the permission, for example <c>read</c>.</summary>
    public string Verb { get; }
}
