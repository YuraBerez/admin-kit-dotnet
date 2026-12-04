using Microsoft.AspNetCore.Authorization;

namespace AdminKit;

/// <summary>
/// The permission that a routable admin page or an admin endpoint needs. Put exactly one on each
/// admin page. It uses the <c>AdminKit</c> scheme and policy, so a default policy of the host is
/// not combined into it. A sensitive permission also needs a multi-factor session.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AdminPermissionAttribute : AuthorizeAttribute, IAuthorizationRequirementData
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="permission">A registered permission name, for example <c>roles.manage</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="permission"/> is null, empty or white space.</exception>
    public AdminPermissionAttribute(string permission)
        : base(AdminKitSchemeName.Value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        Permission = permission;
        AuthenticationSchemes = AdminKitSchemeName.Value;
    }

    /// <summary>The permission name.</summary>
    public string Permission { get; }

    /// <summary>Returns the requirement that AdminKit checks for <see cref="Permission"/>.</summary>
    /// <returns>One requirement.</returns>
    public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new AdminPermissionRequirement(Permission)];
}
