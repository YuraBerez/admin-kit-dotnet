using System.Reflection;
using AdminKit.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Modules;

/// <summary>A menu group of a module, or the core group <c>admin</c> (<see cref="ModuleId"/> null).</summary>
internal sealed record AdminMenuGroupDefinition(string Id, string Title, string? Icon, int Order, string? ModuleId);

/// <summary>A menu entry of a module page.</summary>
internal sealed record AdminMenuItemDefinition(Type Page, string Title, string? Group, string? Icon, int Order, string ModuleId);

/// <summary>A tab of the user detail page; <see cref="UserType"/> null is every user type.</summary>
internal sealed record AdminUserTabDefinition(Type Component, string Title, string Permission, string? UserType, int Order, string ModuleId);

/// <summary>A widget of the dashboard. <paramref name="Key"/> is null for a widget that has only its position ID.</summary>
internal sealed record AdminWidgetDefinition(Type Component, string Title, string Permission, int Order, string ModuleId, string? Key = null, AdminWidgetWidth Width = AdminWidgetWidth.TwoThirds, AdminUserStatsWidget? UserStats = null);

/// <summary>A built-in user widget: one <see cref="Kind"/> of one user type. It shows only when the store supports <see cref="Needs"/>.</summary>
internal sealed record AdminUserStatsWidget(Users.AdminUserType Type, string Kind, AdminUserStatsParts Needs);

/// <summary>
/// A menu link of a built-in module without a page type (for example one link per user type to a
/// page with a route parameter). The menu shows it when the admin holds <paramref name="Permission"/>.
/// </summary>
internal sealed record AdminMenuLinkDefinition(string Href, string Title, Type? Strings, string Group, string? Icon, int Order, string Permission);

/// <summary>
/// An action as the module recorded it. The values are copied from the definition, so the catalog
/// checks every target type the same way; <see cref="Definition"/> is the original
/// <see cref="AdminActionDefinition{TTarget}"/> of <see cref="TargetType"/>.
/// </summary>
internal sealed record AdminActionRegistration(
    Type TargetType,
    object Definition,
    string Id,
    string Title,
    string Permission,
    AdminActionScope Scope,
    bool RequiresConfirmation,
    bool RequiresReason,
    string? UserType,
    int Order,
    bool HasRun,
    string ModuleId,
    string? EntityKey = null,
    bool ChecksItself = false,
    bool OnDeletedRows = false);

/// <summary>What one module recorded in its <see cref="IAdminModule.Configure"/>.</summary>
internal sealed class AdminModuleEntry(IAdminModule module, string id, string displayName, int order, bool isBuiltIn)
{
    public IAdminModule Module { get; } = module;

    public Type Type => Module.GetType();

    public string Id { get; } = id;

    public string DisplayName { get; } = displayName;

    /// <summary>The registration position: built-in modules first, then the host modules in call order.</summary>
    public int Order { get; } = order;

    public bool IsBuiltIn { get; } = isBuiltIn;

    /// <summary>The resource type of the titles and descriptions; null shows them as they are.</summary>
    public Type? Strings { get; set; }

    public List<AdminPermissionDefinition> Permissions { get; } = [];

    public List<Assembly> PageAssemblies { get; } = [];

    public List<AdminMenuGroupDefinition> MenuGroups { get; } = [];

    public List<AdminMenuItemDefinition> MenuItems { get; } = [];

    public List<AdminUserTabDefinition> UserTabs { get; } = [];

    public List<AdminWidgetDefinition> Widgets { get; } = [];

    /// <summary>Menu links without a page type; only built-in modules add them (no public path).</summary>
    public List<AdminMenuLinkDefinition> MenuLinks { get; } = [];

    public List<AdminActionRegistration> Actions { get; } = [];

    /// <summary>The origins that the admin pages may load images from (<c>img-src</c>).</summary>
    public List<string> ImageSources { get; } = [];

    /// <summary>"Module 'id' (Type)", the start of every error line of this module.</summary>
    public string Name => $"Module '{Id}' ({Type.FullName})";
}

/// <summary>
/// The builder that one module gets in <see cref="IAdminModule.Configure"/>. It only records; the
/// catalog checks the records on start. It is frozen when <c>Configure</c> returns.
/// </summary>
internal sealed class AdminModuleBuilder(AdminModuleEntry entry, IServiceCollection services) : IAdminModuleBuilder
{
    private bool _frozen;

    public string ModuleId => entry.Id;

    public IServiceCollection Services
    {
        get
        {
            ThrowIfFrozen();
            return services;
        }
    }

    public IAdminModuleBuilder UseStrings<TResources>()
    {
        ThrowIfFrozen();
        entry.Strings = typeof(TResources);
        return this;
    }

    public IAdminModuleBuilder AddPermission(string name, string description, AdminBuiltInRoles grantTo, bool sensitive = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(description);
        ThrowIfFrozen();
        entry.Permissions.Add(new AdminPermissionDefinition(name, entry.Id, description, grantTo, sensitive));
        return this;
    }

    /// <summary>A sensitive permission that only SuperAdmin holds. Built-in modules only (no public path).</summary>
    public AdminModuleBuilder AddSuperAdminPermission(string name, string description)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(description);
        ThrowIfFrozen();
        entry.Permissions.Add(new AdminPermissionDefinition(name, entry.Id, description, Sensitive: true, SuperAdminOnly: true));
        return this;
    }

    public IAdminModuleBuilder AddPages(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ThrowIfFrozen();
        entry.PageAssemblies.Add(assembly);
        return this;
    }

    public IAdminModuleBuilder AddMenuGroup(string id, string title, string? icon = null, int order = 0)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(title);
        ThrowIfFrozen();
        entry.MenuGroups.Add(new AdminMenuGroupDefinition(id, title, icon, order, entry.Id));
        return this;
    }

    public IAdminModuleBuilder AddMenuItem<TPage>(string title, string? group = null, string? icon = null, int order = 0)
        where TPage : IComponent
    {
        ArgumentNullException.ThrowIfNull(title);
        ThrowIfFrozen();
        entry.MenuItems.Add(new AdminMenuItemDefinition(typeof(TPage), title, group, icon, order, entry.Id));
        return this;
    }

    public IAdminModuleBuilder AddUserTab<TComponent>(string title, string permission, string? userType = null, int order = 0)
        where TComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(permission);
        ThrowIfFrozen();
        entry.UserTabs.Add(new AdminUserTabDefinition(typeof(TComponent), title, permission, userType, order, entry.Id));
        return this;
    }

    public IAdminModuleBuilder AddDashboardWidget<TComponent>(string title, string permission, int order = 0)
        where TComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(permission);
        ThrowIfFrozen();
        entry.Widgets.Add(new AdminWidgetDefinition(typeof(TComponent), title, permission, order, entry.Id));
        return this;
    }

    public IAdminModuleBuilder AddKeyedDashboardWidget<TComponent>(string key, string title, string permission, int order = 0, AdminWidgetWidth width = AdminWidgetWidth.TwoThirds)
        where TComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(permission);
        ThrowIfFrozen();
        entry.Widgets.Add(new AdminWidgetDefinition(typeof(TComponent), title, permission, order, entry.Id, key, width));
        return this;
    }

    public IAdminModuleBuilder AddAction<TTarget>(AdminActionDefinition<TTarget> action)
        where TTarget : notnull
    {
        ArgumentNullException.ThrowIfNull(action);
        ThrowIfFrozen();

        entry.Actions.Add(Registration(action, entry.Id));
        return this;
    }

    /// <summary>The recorded values of an action of the module <paramref name="moduleId"/>.</summary>
    public static AdminActionRegistration Registration<TTarget>(AdminActionDefinition<TTarget> action, string moduleId)
        where TTarget : notnull
    {
        ArgumentNullException.ThrowIfNull(action);

        // A required member can still be null (null!); the catalog reports it at start.
        return new AdminActionRegistration(
            typeof(TTarget),
            action,
            action.Id ?? string.Empty,
            action.Title ?? string.Empty,
            action.Permission ?? string.Empty,
            action.Scope,
            action.RequiresConfirmation,
            action.RequiresReason,
            action.UserType,
            action.Order,
            action.RunAsync is not null,
            moduleId,
            action.EntityKey,
            action.ChecksItself,
            action.OnDeletedRows);
    }

    public IAdminModuleBuilder AddImageSource(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ThrowIfFrozen();
        var normalized = AdminImageSourceOrigin.Normalize(origin);
        if (!entry.ImageSources.Contains(normalized))
        {
            entry.ImageSources.Add(normalized);
        }

        return this;
    }

    public void Freeze() => _frozen = true;

    private void ThrowIfFrozen()
    {
        if (_frozen)
        {
            throw new InvalidOperationException(
                $"The builder of module '{entry.Id}' was used after Configure returned. Record every definition inside Configure.");
        }
    }
}
