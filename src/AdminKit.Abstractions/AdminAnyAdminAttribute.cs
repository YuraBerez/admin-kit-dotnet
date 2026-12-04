using Microsoft.AspNetCore.Authorization;

namespace AdminKit;

/// <summary>
/// The page is open to every signed-in admin, with no permission. AdminKit allows it only on its
/// own shell pages (for example the dashboard and the access-denied page) and the admin's own
/// profile. A module page with it stops the start of the host.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AdminAnyAdminAttribute : AuthorizeAttribute
{
    /// <summary>Creates the attribute.</summary>
    public AdminAnyAdminAttribute()
        : base(AdminKitSchemeName.Value)
    {
        AuthenticationSchemes = AdminKitSchemeName.Value;
    }
}
