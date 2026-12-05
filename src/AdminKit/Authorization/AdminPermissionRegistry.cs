using System.Collections.Frozen;
using System.Reflection;

namespace AdminKit.Authorization;

/// <summary>
/// The registered permissions and the access rules of the admin pages. It is built once, when the
/// host is built, and never changes. <see cref="Errors"/> lists every rule that the definitions or
/// the pages break; the options validation stops the start with them.
/// </summary>
internal sealed class AdminPermissionRegistry
{
    private AdminPermissionRegistry(
        FrozenDictionary<string, AdminPermissionDefinition> permissions,
        IReadOnlyList<Assembly> pageAssemblies,
        FrozenDictionary<Type, AdminPageRule> pages,
        FrozenSet<string> userTypes,
        FrozenSet<string> entities,
        IReadOnlyList<string> errors)
    {
        UserTypes = userTypes;
        Entities = entities;
        Permissions = permissions;
        PageAssemblies = pageAssemblies;
        Pages = pages;
        Errors = errors;
    }

    public FrozenDictionary<string, AdminPermissionDefinition> Permissions { get; }

    /// <summary>The <c>AdminKit</c> assembly first, then the other page assemblies.</summary>
    public IReadOnlyList<Assembly> PageAssemblies { get; }

    /// <summary>The access rule of every valid routable page.</summary>
    public FrozenDictionary<Type, AdminPageRule> Pages { get; }

    public IReadOnlyList<string> Errors { get; }

    /// <summary>The keys of the registered user types (ordinal). A per-type page check builds the permission from these keys.</summary>
    public FrozenSet<string> UserTypes { get; }

    /// <summary>The keys of the registered entities (ordinal). A per-entity page check builds the permission from these keys.</summary>
    public FrozenSet<string> Entities { get; }

    public AdminPermissionDefinition? Find(string name) =>
        name is not null && Permissions.TryGetValue(name, out var definition) ? definition : null;

    /// <summary>Builds and checks the registry.</summary>
    /// <param name="definitions">Every declared permission, built-in ones included.</param>
    /// <param name="pageAssemblies">The page assemblies other than the <c>AdminKit</c> assembly.</param>
    /// <param name="userTypes">The keys of the registered user types.</param>
    /// <param name="entities">The keys of the registered entities.</param>
    public static AdminPermissionRegistry Build(IEnumerable<AdminPermissionDefinition> definitions, IEnumerable<Assembly> pageAssemblies, IEnumerable<string>? userTypes = null, IEnumerable<string>? entities = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(pageAssemblies);

        var errors = new List<string>();
        var permissions = new Dictionary<string, AdminPermissionDefinition>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            if (Check(definition, errors) && !permissions.TryAdd(definition.Name, definition))
            {
                errors.Add($"The permission '{definition.Name}' is registered twice (modules '{permissions[definition.Name].ModuleId}' and '{definition.ModuleId}').");
            }
        }

        var frozen = permissions.ToFrozenDictionary(StringComparer.Ordinal);
        var assemblies = new List<Assembly> { typeof(AdminPermissionRegistry).Assembly };
        assemblies.AddRange(pageAssemblies.Where(a => !assemblies.Contains(a)).Distinct());

        var pages = new Dictionary<Type, AdminPageRule>();
        foreach (var page in assemblies.SelectMany(AdminPageScanner.RoutableComponents))
        {
            if (AdminPageScanner.Read(page, name => frozen.GetValueOrDefault(name), errors) is { } rule)
            {
                pages[page] = rule;
            }
        }

        return new AdminPermissionRegistry(frozen, assemblies, pages.ToFrozenDictionary(), (userTypes ?? []).ToFrozenSet(StringComparer.Ordinal), (entities ?? []).ToFrozenSet(StringComparer.Ordinal), errors);
    }

    private static bool Check(AdminPermissionDefinition definition, List<string> errors)
    {
        var count = errors.Count;
        if (!AdminPermissionName.IsValid(definition.Name))
        {
            errors.Add($"The permission name '{definition.Name}' is not valid: {AdminPermissionName.Rule}.");
        }
        else if (!string.Equals(AdminPermissionName.ModuleOf(definition.Name), definition.ModuleId, StringComparison.Ordinal))
        {
            errors.Add($"The permission '{definition.Name}' must start with its module ID '{definition.ModuleId}.'.");
        }

        if (string.IsNullOrWhiteSpace(definition.Description))
        {
            errors.Add($"The permission '{definition.Name}' has no description.");
        }

        if (definition.SuperAdminOnly && definition.GrantTo != AdminBuiltInRoles.None)
        {
            errors.Add($"The permission '{definition.Name}' is for SuperAdmin only and cannot be granted to other built-in roles.");
        }

        return errors.Count == count;
    }
}
