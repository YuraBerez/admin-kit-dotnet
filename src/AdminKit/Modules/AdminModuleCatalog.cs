using System.Reflection;
using System.Text.RegularExpressions;
using AdminKit.Authorization;
using AdminKit.Security;
using Microsoft.AspNetCore.Components;

namespace AdminKit.Modules;

/// <summary>A valid menu entry with its link (the page route without parameters, relative to the admin prefix).</summary>
internal sealed record AdminMenuEntry(AdminMenuItemDefinition Item, string Href, AdminModuleEntry Module);

/// <summary>A valid tab of the user detail page.</summary>
internal sealed record AdminUserTabEntry(AdminUserTabDefinition Tab, AdminModuleEntry Module);

/// <summary>A valid widget of the dashboard.</summary>
/// <param name="Widget">The definition.</param>
/// <param name="Module">The module that registered it.</param>
/// <param name="Id">
/// <c>&lt;module id&gt;.&lt;key&gt;</c> for a widget with a key, else <c>&lt;module id&gt;.&lt;n&gt;</c>, n the
/// registration position in its module (from 0): it names no type. A key does not change when the
/// module adds another widget; a position does. The dashboard renders it as <c>data-adminkit-widget</c>.
/// </param>
internal sealed record AdminWidgetEntry(AdminWidgetDefinition Widget, AdminModuleEntry Module, string Id);

/// <summary>A valid action on app users (<see cref="AdminUserRef"/>) or on entity rows (<see cref="AdminEntityRef"/>).</summary>
/// <param name="Action">The recorded values; <see cref="AdminActionRegistration.Definition"/> is the <see cref="AdminActionDefinition{TTarget}"/> of its target type.</param>
/// <param name="Module">The module that registered it.</param>
internal sealed record AdminActionEntry(AdminActionRegistration Action, AdminModuleEntry Module)
{
    /// <summary>The definition for the target type, or null for another target type.</summary>
    public AdminActionDefinition<TTarget>? Definition<TTarget>()
        where TTarget : notnull => Action.Definition as AdminActionDefinition<TTarget>;

    /// <summary>
    /// True when the action applies to the target: the target type of the action, the user type
    /// (null is every type) of a user, or the entity of a row.
    /// </summary>
    public bool Fits(object? target) => target switch
    {
        AdminUserRef user => FitsUserType(user.UserType),
        AdminEntityRef row => FitsEntity(row.EntityKey),
        _ => false,
    };

    /// <summary>True for an action on app users of the type (or of every type).</summary>
    public bool FitsUserType(string? userType) => Action.TargetType == typeof(AdminUserRef)
        && (Action.UserType is null || string.Equals(Action.UserType, userType, StringComparison.Ordinal));

    /// <summary>True for an action on the rows of the entity.</summary>
    public bool FitsEntity(string? entityKey) => Action.TargetType == typeof(AdminEntityRef)
        && string.Equals(Action.EntityKey, entityKey, StringComparison.Ordinal);
}

/// <summary>
/// The frozen definitions of every module. It is built once, when the container builds the
/// singleton, and checks the module rules V1 to V17 (docs/plans/modules.md, section 6).
/// <see cref="Errors"/> goes to the options validation with the errors of the permission registry,
/// so the host sees every problem in one exception.
/// </summary>
internal sealed partial class AdminModuleCatalog
{
    public const int MaxIdLength = 50;

    /// <summary>The longest action ID: the limit of the audit action name.</summary>
    public const int MaxActionIdLength = 100;

    /// <summary>The core group Administration: the built-in modules roles, admins and audit join it.</summary>
    public static readonly AdminMenuGroupDefinition AdminGroup = new(AdminReservedIds.AdminGroup, "MenuAdministration", null, 1000, null);

    private static readonly string[] ReservedPaths = ["_blazor", "_framework", "_content", AdminCookieEvents.KeepAlivePath.Trim('/')];

    private AdminModuleCatalog(
        IReadOnlyList<AdminModuleEntry> modules,
        IReadOnlyList<Assembly> pageAssemblies,
        IReadOnlyList<AdminMenuGroupDefinition> menuGroups,
        IReadOnlyList<AdminMenuEntry> menuItems,
        IReadOnlyList<AdminUserTabEntry> userTabs,
        IReadOnlyList<AdminWidgetEntry> widgets,
        IReadOnlyList<AdminActionEntry> actions,
        IReadOnlyList<string> errors)
    {
        Modules = modules;
        PageAssemblies = pageAssemblies;
        MenuGroups = menuGroups;
        MenuItems = menuItems;
        UserTabs = userTabs;
        Widgets = widgets;
        Actions = actions;
        Errors = errors;
    }

    /// <summary>Built-in modules first, then the host modules in the order of the AddModule calls.</summary>
    public IReadOnlyList<AdminModuleEntry> Modules { get; }

    /// <summary>The permissions of every module, in module order.</summary>
    public IEnumerable<AdminPermissionDefinition> Permissions => Modules.SelectMany(m => m.Permissions);

    /// <summary>The page assemblies of the modules (not the <c>AdminKit</c> assembly, not a rejected one).</summary>
    public IReadOnlyList<Assembly> PageAssemblies { get; }

    /// <summary>The core group and the groups of the modules.</summary>
    public IReadOnlyList<AdminMenuGroupDefinition> MenuGroups { get; }

    /// <summary>The valid menu entries of the modules.</summary>
    public IReadOnlyList<AdminMenuEntry> MenuItems { get; }

    /// <summary>The valid user tabs, sorted by order, title key and module order.</summary>
    public IReadOnlyList<AdminUserTabEntry> UserTabs { get; }

    /// <summary>The valid dashboard widgets, sorted by order, title key and module order.</summary>
    public IReadOnlyList<AdminWidgetEntry> Widgets { get; }

    /// <summary>The menu links without a page type of the built-in modules, with their module.</summary>
    public IEnumerable<(AdminMenuLinkDefinition Link, AdminModuleEntry Module)> MenuLinks =>
        Modules.Where(m => m.IsBuiltIn).SelectMany(m => m.MenuLinks.Select(l => (l, m)));

    /// <summary>The valid actions, sorted by order, title key and module order.</summary>
    public IReadOnlyList<AdminActionEntry> Actions { get; }

    /// <summary>The distinct image origins of all modules, in order, for the CSP <c>img-src</c>.</summary>
    public IReadOnlyList<string> ImageSources => [.. Modules.SelectMany(m => m.ImageSources).Distinct(StringComparer.Ordinal)];

    public IReadOnlyList<string> Errors { get; }

    /// <summary>The valid action with the ID, or null.</summary>
    public AdminActionEntry? FindAction(string? actionId) => Actions.FirstOrDefault(a => string.Equals(a.Action.Id, actionId, StringComparison.Ordinal));

    public AdminModuleEntry? Find(string? moduleId) => Modules.FirstOrDefault(m => string.Equals(m.Id, moduleId, StringComparison.Ordinal));

    /// <summary>Builds and checks the catalog.</summary>
    /// <param name="modules">The registered modules, in order.</param>
    /// <param name="hostApplicationName">The host application assembly name (<c>IHostEnvironment.ApplicationName</c>); its pages are rejected.</param>
    /// <param name="routableComponents">The routable components of an assembly; tests replace it.</param>
    public static AdminModuleCatalog Build(
        IReadOnlyList<AdminModuleEntry> modules,
        string? hostApplicationName,
        Func<Assembly, IEnumerable<Type>>? routableComponents = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        routableComponents ??= AdminPageScanner.RoutableComponents;
        var adminKit = typeof(AdminModuleCatalog).Assembly;
        var errors = new List<string>();

        CheckModules(modules, errors);
        var groups = CheckGroups(modules, errors);

        // Pages (V5 to V8, V10). Routes of every scanned assembly go to the duplicate check (V9).
        var pageAssemblies = new List<Assembly>();
        var owners = new Dictionary<Assembly, AdminModuleEntry>();
        var routes = new Dictionary<string, (Type Page, string Template)>(StringComparer.Ordinal);
        var routables = new Dictionary<Assembly, HashSet<Type>> { [adminKit] = [.. routableComponents(adminKit)] };
        CheckDuplicateRoutes(routables[adminKit], routes, errors);

        foreach (var module in modules)
        {
            foreach (var assembly in module.PageAssemblies)
            {
                var name = assembly.GetName().Name;
                if (assembly == adminKit || (hostApplicationName is not null && string.Equals(name, hostApplicationName, StringComparison.Ordinal)))
                {
                    errors.Add($"{module.Name}: AddPages({name}) is not allowed. Put the admin pages of a module in their own assembly; the AdminKit assembly and the host application assembly cannot be page assemblies.");
                    continue;
                }

                if (owners.TryGetValue(assembly, out var owner))
                {
                    errors.Add($"{module.Name}: the page assembly {name} is already added by {owner.Name}. Add a page assembly once.");
                    continue;
                }

                owners[assembly] = module;
                pageAssemblies.Add(assembly);
                var pages = routables[assembly] = [.. routableComponents(assembly)];
                if (pages.Count == 0)
                {
                    errors.Add($"{module.Name}: the page assembly {name} has no routable component.");
                    continue;
                }

                foreach (var page in pages)
                {
                    CheckModuleRoutes(module, page, errors);
                }

                CheckDuplicateRoutes(pages, routes, errors);
            }
        }

        var menu = CheckMenuItems(modules, groups, routables, errors);
        var (tabs, widgets) = CheckSlots(modules, errors);
        var actions = CheckActions(modules, errors);
        return new AdminModuleCatalog(modules, pageAssemblies, groups, menu, tabs, widgets, actions, errors);
    }

    /// <summary>The route template in a form where two templates that the router cannot tell apart are equal.</summary>
    public static string NormalizeRoute(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var segments = template.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => !s.StartsWith('{') ? s.ToUpperInvariant() : s.StartsWith("{*", StringComparison.Ordinal) ? "{*}" : "{}");
        return "/" + string.Join('/', segments);
    }

    /// <summary>The first route of the page without parameters, without the leading slash; null when there is none.</summary>
    public static string? MenuHref(Type page) =>
        page.GetCustomAttributes<RouteAttribute>(inherit: false)
            .Select(r => r.Template)
            .FirstOrDefault(t => !t.Contains('{', StringComparison.Ordinal))?
            .TrimStart('/');

    private static void CheckModules(IReadOnlyList<AdminModuleEntry> modules, List<string> errors)
    {
        var ids = new Dictionary<string, AdminModuleEntry>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (!IsValidId(module.Id))
            {
                errors.Add($"{module.Name}: the module ID '{module.Id}' is not valid. Use ^[a-z][a-z0-9_]*$, at most {MaxIdLength} characters.");
            }
            else if (!ids.TryAdd(module.Id, module))
            {
                errors.Add($"{module.Name}: the module ID '{module.Id}' is already used by {ids[module.Id].Type.FullName}. Register a module once and give each module its own ID.");
            }

            if (string.IsNullOrWhiteSpace(module.DisplayName))
            {
                errors.Add($"{module.Name}: DisplayName is empty.");
            }

            if (!module.IsBuiltIn && AdminReservedIds.IsReserved(module.Id) && !AdminReservedIds.IsOwnPackageId(module.Type, module.Id))
            {
                errors.Add(AdminReservedIds.Message(module.Name, "module ID", module.Id));
            }
        }
    }

    private static List<AdminMenuGroupDefinition> CheckGroups(IReadOnlyList<AdminModuleEntry> modules, List<string> errors)
    {
        var groups = new List<AdminMenuGroupDefinition> { AdminGroup };
        var ids = new HashSet<string>(StringComparer.Ordinal) { AdminGroup.Id };
        foreach (var module in modules)
        {
            foreach (var group in module.MenuGroups)
            {
                var count = errors.Count;
                if (!module.IsBuiltIn && AdminReservedIds.IsReserved(group.Id) && !AdminReservedIds.IsOwnPackageId(module.Type, group.Id))
                {
                    errors.Add(AdminReservedIds.Message(module.Name, "menu group ID", group.Id));
                }
                else if (!IsGroupIdOf(module.Id, group.Id))
                {
                    errors.Add($"{module.Name}: the menu group ID '{group.Id}' is not valid. Use '{module.Id}' or '{module.Id}.<name>' (name: ^[a-z][a-z0-9_]*$).");
                }
                else if (!ids.Add(group.Id))
                {
                    errors.Add($"{module.Name}: the menu group '{group.Id}' is registered twice.");
                }

                if (string.IsNullOrWhiteSpace(group.Title))
                {
                    errors.Add($"{module.Name}: the menu group '{group.Id}' has no title.");
                }

                if (errors.Count == count)
                {
                    groups.Add(group);
                }
            }
        }

        return groups;
    }

    private static void CheckModuleRoutes(AdminModuleEntry module, Type page, List<string> errors)
    {
        foreach (var template in page.GetCustomAttributes<RouteAttribute>(inherit: false).Select(r => r.Template))
        {
            var path = template.Trim('/');
            var first = path.Split('/')[0];
            if (ReservedPaths.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add($"{module.Name}: the page {page.FullName} has the route '{template}', which is under a path that AdminKit reserves ({string.Join(", ", ReservedPaths)}).");
            }

            if (IsValidId(module.Id) && !string.Equals(first, module.Id, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{module.Name}: the page {page.FullName} has the route '{template}'. Every route of a module page is '/{module.Id}' or starts with '/{module.Id}/'.");
            }
        }
    }

    private static void CheckDuplicateRoutes(IEnumerable<Type> pages, Dictionary<string, (Type Page, string Template)> routes, List<string> errors)
    {
        foreach (var page in pages)
        {
            var templates = page.GetCustomAttributes<RouteAttribute>(inherit: false).Select(r => r.Template);
            foreach (var template in templates.DistinctBy(NormalizeRoute))
            {
                if (!routes.TryAdd(NormalizeRoute(template), (page, template)))
                {
                    var other = routes[NormalizeRoute(template)];
                    errors.Add($"The route '{template}' of {page.FullName} clashes with the route '{other.Template}' of {other.Page.FullName}. Two admin pages cannot have the same route.");
                }
            }
        }
    }

    private static List<AdminMenuEntry> CheckMenuItems(
        IReadOnlyList<AdminModuleEntry> modules,
        List<AdminMenuGroupDefinition> groups,
        Dictionary<Assembly, HashSet<Type>> routables,
        List<string> errors)
    {
        var adminKit = typeof(AdminModuleCatalog).Assembly;
        var entries = new List<AdminMenuEntry>();
        var pages = new HashSet<Type>();
        foreach (var module in modules)
        {
            foreach (var item in module.MenuItems)
            {
                var count = errors.Count;
                var own = module.IsBuiltIn ? item.Page.Assembly == adminKit : module.PageAssemblies.Contains(item.Page.Assembly) && item.Page.Assembly != adminKit;
                var href = MenuHref(item.Page);
                if (!routables.TryGetValue(item.Page.Assembly, out var routable) || !routable.Contains(item.Page))
                {
                    errors.Add($"{module.Name}: the menu item page {item.Page.FullName} is not a routable page in a page assembly of the module.");
                }
                else if (!own)
                {
                    errors.Add($"{module.Name}: the menu item page {item.Page.FullName} is not in a page assembly of this module.");
                }
                else if (href is null)
                {
                    errors.Add($"{module.Name}: the menu item page {item.Page.FullName} has no route without parameters.");
                }

                if (!pages.Add(item.Page))
                {
                    errors.Add($"{module.Name}: the page {item.Page.FullName} is in the menu twice.");
                }

                if (string.IsNullOrWhiteSpace(item.Title))
                {
                    errors.Add($"{module.Name}: the menu item of {item.Page.FullName} has no title.");
                }

                if (item.Group is not null && !groups.Any(g => string.Equals(g.Id, item.Group, StringComparison.Ordinal)))
                {
                    errors.Add($"{module.Name}: the menu item of {item.Page.FullName} names the menu group '{item.Group}', which is not registered.");
                }

                if (errors.Count == count)
                {
                    entries.Add(new AdminMenuEntry(item, href!, module));
                }
            }
        }

        return entries;
    }

    private static (List<AdminUserTabEntry> Tabs, List<AdminWidgetEntry> Widgets) CheckSlots(IReadOnlyList<AdminModuleEntry> modules, List<string> errors)
    {
        var permissions = modules.SelectMany(m => m.Permissions).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var tabs = new List<AdminUserTabEntry>();
        var widgets = new List<AdminWidgetEntry>();
        var tabTypes = new Dictionary<Type, List<string?>>();
        var widgetTypes = new HashSet<Type>();
        var widgetKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var tab in module.UserTabs)
            {
                var count = errors.Count;
                var part = $"the user tab {tab.Component.FullName}";
                var once = AddTab(tabTypes, tab.Component, tab.UserType);
                CheckSlot(module, part, tab.Component, tab.Title, tab.Permission, permissions, once, "Register a tab component once for each user type, or once for every user type (null).", errors);
                if (!HasUserParameter(tab.Component))
                {
                    errors.Add($"{module.Name}: {part} has no public [Parameter] property 'User' of type {typeof(AdminUserRef).FullName}.");
                }

                if (tab.UserType is not null && !IdPattern().IsMatch(tab.UserType))
                {
                    errors.Add($"{module.Name}: {part} has the user type '{tab.UserType}', which is not valid. Use ^[a-z][a-z0-9_]*$, or null for every user type.");
                }

                if (errors.Count == count)
                {
                    tabs.Add(new AdminUserTabEntry(tab, module));
                }
            }

            for (var position = 0; position < module.Widgets.Count; position++)
            {
                var widget = module.Widgets[position];
                var count = errors.Count;
                var once = widget.UserStats is not null || widgetTypes.Add(widget.Component);
                var part = $"the dashboard widget {widget.Component.FullName}";
                CheckSlot(module, part, widget.Component, widget.Title, widget.Permission, permissions, once, "Register a component once in a slot.", errors);
                if (widget.Key is not null && (widget.Key.Length > MaxIdLength || !WidgetKeyPattern().IsMatch(widget.Key)))
                {
                    errors.Add($"{module.Name}: {part} has the key '{widget.Key}', which is not valid. Use ^[a-z][a-z0-9_.-]*$ with at most {MaxIdLength} characters.");
                }
                else if (widget.Key is not null && !widgetKeys.Add(module.Id + "." + widget.Key))
                {
                    errors.Add($"{module.Name}: {part} has the key '{widget.Key}', which another widget of the module already has. A widget key is unique in its module.");
                }

                if (!Enum.IsDefined(widget.Width))
                {
                    errors.Add($"{module.Name}: {part} has the width {(int)widget.Width}, which is not valid. Use AdminWidgetWidth.Third, TwoThirds or Full.");
                }

                if (errors.Count == count)
                {
                    widgets.Add(new AdminWidgetEntry(widget, module, widget.Key is null ? FormattableString.Invariant($"{module.Id}.{position}") : $"{module.Id}.{widget.Key}"));
                }
            }
        }

        return (
            [.. tabs.OrderBy(t => t.Tab.Order).ThenBy(t => t.Tab.Title, StringComparer.Ordinal).ThenBy(t => t.Module.Order)],
            [.. widgets.OrderBy(w => w.Widget.Order).ThenBy(w => w.Widget.Title, StringComparer.Ordinal).ThenBy(w => w.Module.Order)]);
    }

    private static List<AdminActionEntry> CheckActions(IReadOnlyList<AdminModuleEntry> modules, List<string> errors)
    {
        var permissions = modules.SelectMany(m => m.Permissions).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var ids = new Dictionary<string, AdminModuleEntry>(StringComparer.Ordinal);
        var actions = new List<AdminActionEntry>();
        foreach (var module in modules)
        {
            foreach (var action in module.Actions)
            {
                var count = errors.Count;
                var part = $"the action '{action.Id}'";
                if (action.Id.Length > MaxActionIdLength || !ActionIdPattern().IsMatch(action.Id))
                {
                    errors.Add($"{module.Name}: {part} has an ID that is not valid. Use '<module id>.[<scope>.]<verb>': 2 to 4 segments of ^[a-z][a-z0-9_]*$, at most {MaxActionIdLength} characters.");
                }
                else if (!string.Equals(action.Id[..action.Id.IndexOf('.', StringComparison.Ordinal)], module.Id, StringComparison.Ordinal))
                {
                    errors.Add($"{module.Name}: {part} does not start with the module ID. Use '{module.Id}.<verb>'.");
                }
                else if (!ids.TryAdd(action.Id, module))
                {
                    errors.Add($"{module.Name}: {part} is already registered by {ids[action.Id].Name}. An action ID is unique.");
                }

                if (string.IsNullOrWhiteSpace(action.Title))
                {
                    errors.Add($"{module.Name}: {part} has no title.");
                }

                if (!action.HasRun)
                {
                    errors.Add($"{module.Name}: {part} has no RunAsync.");
                }

                if ((action.Scope & AdminActionScope.RowAndBulk) == 0 || (action.Scope & ~AdminActionScope.RowAndBulk) != 0)
                {
                    errors.Add($"{module.Name}: {part} has the scope '{action.Scope}', which is not valid. Use Row, Bulk or RowAndBulk.");
                }

                // V14: the target type, and the user type or the entity key that goes with it.
                if (action.TargetType != typeof(AdminUserRef) && action.TargetType != typeof(AdminEntityRef))
                {
                    errors.Add($"{module.Name}: {part} has the target type {action.TargetType.FullName}. Actions are on {typeof(AdminUserRef).FullName} or {typeof(AdminEntityRef).FullName}.");
                }
                else if (action.TargetType == typeof(AdminUserRef) && action.EntityKey is not null)
                {
                    errors.Add($"{module.Name}: {part} is an action on app users and has the entity key '{action.EntityKey}'. Use null.");
                }
                else if (action.TargetType == typeof(AdminEntityRef) && (action.EntityKey is null || !IdPattern().IsMatch(action.EntityKey)))
                {
                    errors.Add($"{module.Name}: {part} is an action on entity rows and needs the key of a registered entity in EntityKey (^[a-z][a-z0-9_]*$).");
                }
                else if (action.TargetType == typeof(AdminEntityRef) && action.UserType is not null)
                {
                    errors.Add($"{module.Name}: {part} is an action on entity rows and has the user type '{action.UserType}'. Use null.");
                }

                if (!permissions.Contains(action.Permission))
                {
                    errors.Add($"{module.Name}: {part} needs the permission '{action.Permission}', which is not registered. Register it with AddPermission in its module.");
                }

                if (action.UserType is not null && !IdPattern().IsMatch(action.UserType))
                {
                    errors.Add($"{module.Name}: {part} has the user type '{action.UserType}', which is not valid. Use ^[a-z][a-z0-9_]*$, or null for every user type.");
                }

                if (errors.Count == count)
                {
                    actions.Add(new AdminActionEntry(action, module));
                }
            }
        }

        return [.. actions.OrderBy(a => a.Action.Order).ThenBy(a => a.Action.Title, StringComparer.Ordinal).ThenBy(a => a.Module.Order)];
    }

    private static void CheckSlot(AdminModuleEntry module, string part, Type component, string title, string permission, HashSet<string> permissions, bool once, string twiceHint, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            errors.Add($"{module.Name}: {part} has no title.");
        }

        if (!permissions.Contains(permission))
        {
            errors.Add($"{module.Name}: {part} needs the permission '{permission}', which is not registered. Register it with AddPermission in its module.");
        }

        if (component.IsAbstract)
        {
            errors.Add($"{module.Name}: {part} is abstract.");
        }

        if (component.IsDefined(typeof(RouteAttribute), inherit: false))
        {
            errors.Add($"{module.Name}: {part} is routable ([Route]). A tab or a widget is not a page; remove the route.");
        }

        if (!once)
        {
            errors.Add($"{module.Name}: {part} is registered twice. {twiceHint}");
        }
    }

    /// <summary>
    /// Records a user tab: a component is a tab once per user type. A registration for every user
    /// type (null) is exclusive, so that one component never shows twice for one user type.
    /// </summary>
    /// <returns>False when the registration overlaps an earlier one of the same component.</returns>
    private static bool AddTab(Dictionary<Type, List<string?>> registered, Type component, string? userType)
    {
        if (!registered.TryGetValue(component, out var userTypes))
        {
            registered[component] = [userType];
            return true;
        }

        if (userType is null || userTypes.Contains(null) || userTypes.Contains(userType))
        {
            return false;
        }

        userTypes.Add(userType);
        return true;
    }

    /// <summary>
    /// The most derived public instance property <c>User</c> is a parameter of type
    /// <see cref="AdminUserRef"/>. The walk with <c>DeclaredOnly</c> avoids an
    /// <see cref="AmbiguousMatchException"/> when a class hides the base property with <c>new</c>.
    /// </summary>
    private static bool HasUserParameter(Type component)
    {
        for (var type = component; type is not null; type = type.BaseType)
        {
            if (type.GetProperty("User", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is { } property)
            {
                return property.PropertyType == typeof(AdminUserRef)
                    && property.SetMethod is { IsPublic: true }
                    && property.IsDefined(typeof(ParameterAttribute), inherit: true);
            }
        }

        return false;
    }

    private static bool IsValidId(string id) => id.Length <= MaxIdLength && IdPattern().IsMatch(id);

    private static bool IsGroupIdOf(string moduleId, string groupId) =>
        string.Equals(groupId, moduleId, StringComparison.Ordinal)
        || (groupId.StartsWith(moduleId + ".", StringComparison.Ordinal) && IdPattern().IsMatch(groupId[(moduleId.Length + 1)..]));

    [GeneratedRegex("^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9_.-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex WidgetKeyPattern();

    // The rule of the audit action name: 2 to 4 segments.
    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*){1,3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ActionIdPattern();
}
