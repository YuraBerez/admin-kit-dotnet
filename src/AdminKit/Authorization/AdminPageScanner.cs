using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

namespace AdminKit.Authorization;

/// <summary>How a routable admin page is protected.</summary>
internal enum AdminPageAccess
{
    /// <summary><c>[AdminPermission]</c>: the admin needs the permission.</summary>
    Permission = 0,

    /// <summary><c>[AdminAnyAdmin]</c>: every signed-in admin (AdminKit pages only).</summary>
    AnyAdmin = 1,

    /// <summary><c>[AllowAnonymous]</c>: no sign-in, for example the not-found page (AdminKit pages only).</summary>
    Anonymous = 2,

    /// <summary>
    /// <c>[AdminUserTypePermission]</c>: the permission <c>users.&lt;type&gt;.&lt;verb&gt;</c> of the user
    /// type in the route (AdminKit pages only). A check without route values denies.
    /// </summary>
    UserType = 3,

    /// <summary>
    /// <c>[AdminEntityPermission]</c>: the permission <c>entities.&lt;entity&gt;.&lt;verb&gt;</c> of the
    /// entity in the route (AdminKit pages only). A check without route values denies.
    /// </summary>
    Entity = 4,
}

/// <summary>The access rule of a routable admin page.</summary>
/// <param name="Page">The page.</param>
/// <param name="Routes">Its route templates.</param>
/// <param name="Access">The kind of rule.</param>
/// <param name="Permission">The permission of <see cref="AdminPageAccess.Permission"/>.</param>
/// <param name="UserTypeVerb">The verb of <see cref="AdminPageAccess.UserType"/> and <see cref="AdminPageAccess.Entity"/>.</param>
internal sealed record AdminPageRule(Type Page, IReadOnlyList<string> Routes, AdminPageAccess Access, string? Permission, string? UserTypeVerb = null);

/// <summary>
/// Reads the access rule of every routable component in the page assemblies. #5 scans the
/// <c>AdminKit</c> assembly; #7 adds the page assemblies of modules.
/// </summary>
internal static class AdminPageScanner
{
    public static IEnumerable<Type> RoutableComponents(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IComponent).IsAssignableFrom(t) && t.IsDefined(typeof(RouteAttribute), inherit: false))
            .OrderBy(t => t.FullName, StringComparer.Ordinal);
    }

    /// <summary>
    /// Reads the rule of <paramref name="page"/>. Returns null and adds to <paramref name="errors"/>
    /// when the page breaks a rule.
    /// </summary>
    public static AdminPageRule? Read(Type page, Func<string, AdminPermissionDefinition?> findPermission, ICollection<string> errors)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(findPermission);
        ArgumentNullException.ThrowIfNull(errors);

        var routes = page.GetCustomAttributes<RouteAttribute>(inherit: false).Select(r => r.Template).ToList();
        var where = $"{page.FullName} ({string.Join(", ", routes.Select(r => "'" + r + "'"))})";
        var permission = page.GetCustomAttribute<AdminPermissionAttribute>(inherit: false);
        var anyAdmin = page.IsDefined(typeof(AdminAnyAdminAttribute), inherit: false);
        var userType = page.GetCustomAttribute<AdminUserTypePermissionAttribute>(inherit: false);
        var entity = page.GetCustomAttribute<AdminEntityPermissionAttribute>(inherit: false);
        // Inherited, as the endpoint metadata reads it: [AllowAnonymous] on a base class turns off
        // endpoint authorization for the page.
        var anonymous = page.GetCustomAttributes(inherit: true).OfType<IAllowAnonymous>().Any();
        var count = (permission is null ? 0 : 1) + (anyAdmin ? 1 : 0) + (anonymous ? 1 : 0) + (userType is null ? 0 : 1) + (entity is null ? 0 : 1);
        var isAdminKitPage = page.Assembly == typeof(AdminPageScanner).Assembly;
        var errorCount = errors.Count;

        if (count == 0)
        {
            errors.Add($"The admin page {where} has no [AdminPermission(\"...\")]. Add the permission that the page needs.");
        }
        else if (count > 1)
        {
            errors.Add($"The admin page {where} has more than one of [AdminPermission], [AdminAnyAdmin] and [AllowAnonymous]. Use exactly one.");
        }

        if (page.GetCustomAttributes(inherit: true).OfType<IAuthorizeData>().Any(a => a is not AdminPermissionAttribute and not AdminAnyAdminAttribute and not AdminUserTypePermissionAttribute and not AdminEntityPermissionAttribute))
        {
            errors.Add($"The admin page {where} has an [Authorize] attribute. Use [AdminPermission(\"...\")] instead.");
        }

        if (anyAdmin && !isAdminKitPage)
        {
            errors.Add($"The admin page {where} has [AdminAnyAdmin]. Only AdminKit's own pages can be open to every admin; use [AdminPermission(\"...\")].");
        }

        if (anonymous && !isAdminKitPage)
        {
            errors.Add($"The admin page {where} has [AllowAnonymous]. Only AdminKit's own pages can be anonymous; use [AdminPermission(\"...\")].");
        }

        if (userType is not null && !isAdminKitPage)
        {
            errors.Add($"The admin page {where} has [AdminUserTypePermission]. Only AdminKit's own pages can use it.");
        }

        if (userType is not null && (routes.Count == 0 || !routes.All(r => r.Contains("{type}", StringComparison.Ordinal))))
        {
            errors.Add($"The admin page {where} has [AdminUserTypePermission], but a route has no parameter {{type}}.");
        }

        if (entity is not null && !isAdminKitPage)
        {
            errors.Add($"The admin page {where} has [AdminEntityPermission]. Only AdminKit's own pages can use it.");
        }

        if (entity is not null && (routes.Count == 0 || !routes.All(r => r.Contains("{entity}", StringComparison.Ordinal))))
        {
            errors.Add($"The admin page {where} has [AdminEntityPermission], but a route has no parameter {{entity}}.");
        }

        if (permission is not null && findPermission(permission.Permission) is null)
        {
            errors.Add($"The admin page {where} needs the permission '{permission.Permission}', which is not registered.");
        }

        if (errors.Count != errorCount)
        {
            return null;
        }

        if (userType is not null)
        {
            return new AdminPageRule(page, routes, AdminPageAccess.UserType, null, userType.Verb);
        }

        if (entity is not null)
        {
            return new AdminPageRule(page, routes, AdminPageAccess.Entity, null, entity.Verb);
        }

        return permission is not null
            ? new AdminPageRule(page, routes, AdminPageAccess.Permission, permission.Permission)
            : new AdminPageRule(page, routes, anyAdmin ? AdminPageAccess.AnyAdmin : AdminPageAccess.Anonymous, null);
    }
}
