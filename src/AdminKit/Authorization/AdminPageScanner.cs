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
}

/// <summary>The access rule of a routable admin page.</summary>
internal sealed record AdminPageRule(Type Page, IReadOnlyList<string> Routes, AdminPageAccess Access, string? Permission);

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
        // Inherited, as the endpoint metadata reads it: [AllowAnonymous] on a base class turns off
        // endpoint authorization for the page.
        var anonymous = page.GetCustomAttributes(inherit: true).OfType<IAllowAnonymous>().Any();
        var count = (permission is null ? 0 : 1) + (anyAdmin ? 1 : 0) + (anonymous ? 1 : 0);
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

        if (page.GetCustomAttributes(inherit: true).OfType<IAuthorizeData>().Any(a => a is not AdminPermissionAttribute and not AdminAnyAdminAttribute))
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

        if (permission is not null && findPermission(permission.Permission) is null)
        {
            errors.Add($"The admin page {where} needs the permission '{permission.Permission}', which is not registered.");
        }

        if (errors.Count != errorCount)
        {
            return null;
        }

        return permission is not null
            ? new AdminPageRule(page, routes, AdminPageAccess.Permission, permission.Permission)
            : new AdminPageRule(page, routes, anyAdmin ? AdminPageAccess.AnyAdmin : AdminPageAccess.Anonymous, null);
    }
}
