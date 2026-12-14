using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Modules;

/// <summary>
/// The registered modules, in order. <see cref="Add"/> calls <see cref="IAdminModule.Configure"/>
/// at once, exactly one time. The catalog freezes the set when the container builds it; an
/// <c>AddModule</c> after that throws.
/// </summary>
internal sealed class AdminModuleSet(IServiceCollection services)
{
    /// <summary>The order of the menu group Users: after the core group Administration.</summary>
    public const int UsersGroupOrder = 1100;

    /// <summary>The order of the menu group Data: before the core group Administration.</summary>
    public const int EntitiesGroupOrder = 900;

    private readonly List<AdminModuleEntry> _entries = [];
    private readonly List<AdminUserType> _userTypes = [];
    private readonly List<AdminEntity> _entities = [];

    public bool IsFrozen { get; private set; }

    public IReadOnlyList<AdminModuleEntry> Entries => _entries;

    /// <summary>The user types of <c>AddUserStore</c>, in call order (also the ones that break a rule).</summary>
    public IReadOnlyList<AdminUserType> UserTypes => _userTypes;

    /// <summary>The entities of <c>AddEntity</c>, in call order (also the ones that break a rule).</summary>
    public IReadOnlyList<AdminEntity> Entities => _entities;

    public AdminModuleEntry Add(IAdminModule module, bool isBuiltIn = false)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (IsFrozen)
        {
            throw new InvalidOperationException(
                $"AddModule({module.GetType().FullName}) was called after the service provider was built. Add every module before builder.Build().");
        }

        var entry = new AdminModuleEntry(module, module.Id ?? string.Empty, module.DisplayName ?? string.Empty, _entries.Count, isBuiltIn);
        var builder = new AdminModuleBuilder(entry, services);
        try
        {
            module.Configure(builder);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"{entry.Name}: Configure threw an exception. See the inner exception.", ex);
        }
        finally
        {
            builder.Freeze();
        }

        _entries.Add(entry);
        return entry;
    }

    /// <summary>
    /// Records a user type and adds its definitions to the built-in module <c>users</c> after that
    /// module's <c>Configure</c> returned: the permissions and the actions of its capabilities,
    /// the menu group Users (first type) and the menu link of the type. A type with a key that is not valid or
    /// already used adds no definition; the user type catalog reports it on start.
    /// </summary>
    public void AddUserType(AdminUserType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (IsFrozen)
        {
            throw new InvalidOperationException(
                $"AddUserStore(\"{type.Key}\") was called after the service provider was built. Add every user store before builder.Build().");
        }

        var users = _entries.FirstOrDefault(e => e.IsBuiltIn && string.Equals(e.Id, AdminUserTypeCatalog.ModuleId, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The built-in module 'users' is not registered.");
        var usable = AdminUserTypeCatalog.IsValidKey(type.Key)
            && !AdminUserTypeCatalog.ReservedKeys.Contains(type.Key)
            && !_userTypes.Any(t => string.Equals(t.Key, type.Key, StringComparison.Ordinal));
        _userTypes.Add(type);
        if (!usable)
        {
            return;
        }

        if (users.MenuGroups.Count == 0)
        {
            users.MenuGroups.Add(new AdminMenuGroupDefinition(AdminUserTypeCatalog.ModuleId, "MenuUsers", Icons.Material.Outlined.Group, UsersGroupOrder, users.Id));
        }

        AddPermission(users, type, AdminUserVerbs.Read, "PermissionUsersRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager, sensitive: false);
        if (type.Has(AdminUserCapabilities.EditProfile))
        {
            AddPermission(users, type, AdminUserVerbs.Edit, "PermissionUsersEdit", AdminBuiltInRoles.Admin, sensitive: false);
        }

        if (type.Has(AdminUserCapabilities.ChangeEmail))
        {
            AddPermission(users, type, AdminUserVerbs.ChangeEmail, "PermissionUsersChangeEmail", AdminBuiltInRoles.Admin, sensitive: true);
        }

        if (type.Has(AdminUserCapabilities.ResetPassword))
        {
            AddPermission(users, type, AdminUserVerbs.ResetPassword, "PermissionUsersResetPassword", AdminBuiltInRoles.Admin, sensitive: true);
        }

        if (type.Has(AdminUserCapabilities.Block))
        {
            AddPermission(users, type, AdminUserVerbs.Block, "PermissionUsersBlock", AdminBuiltInRoles.Admin, sensitive: true);
        }

        if (typeof(IAdminUserStatsStore).IsAssignableFrom(type.StoreType))
        {
            foreach (var (kind, title, order, width, needs) in AdminUserStatsKinds.All)
            {
                users.Widgets.Add(new AdminWidgetDefinition(
                    typeof(Users.UserStatsWidget),
                    title,
                    type.Permission(AdminUserVerbs.Read),
                    order,
                    users.Id,
                    $"{type.Key}.{kind}",
                    width,
                    new AdminUserStatsWidget(type, kind, needs)));
                // A user widget needs the stats parts of its store: no part, no widget.
                services.AddSingleton<IAdminWidgetAvailability>(
                    new Users.AdminUserStatsAvailability($"{users.Id}.{type.Key}.{kind}", new AdminUserStatsWidget(type, kind, needs)));
            }
        }

        foreach (var action in AdminUserActions.For(type))
        {
            users.Actions.Add(AdminModuleBuilder.Registration(action, users.Id));
        }

        users.MenuLinks.Add(new AdminMenuLinkDefinition(
            AdminUserTypeCatalog.ModuleId + "/" + type.Key,
            type.DisplayName,
            type.Strings,
            AdminUserTypeCatalog.ModuleId,
            type.Icon ?? Icons.Material.Outlined.Person,
            type.Order,
            type.Permission(AdminUserVerbs.Read)));
    }

    private static void AddPermission(AdminModuleEntry users, AdminUserType type, string verb, string description, AdminBuiltInRoles grantTo, bool sensitive) =>
        users.Permissions.Add(new AdminPermissionDefinition(type.Permission(verb), users.Id, description, grantTo, sensitive)
        {
            DescriptionArgument = type.DisplayName,
            DescriptionArgumentStrings = type.Strings,
        });

    /// <summary>
    /// Records an entity and adds its definitions to the built-in module <c>entities</c>: one
    /// permission per enabled operation, the menu group Data (first entity without a menu group), the
    /// built-in and host actions on its rows, and the menu link. An entity with a key that is not valid or already used adds no definition; the
    /// entity catalog reports it on start.
    /// </summary>
    public void AddEntity(AdminEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (IsFrozen)
        {
            throw new InvalidOperationException(
                $"AddEntity(\"{entity.Key}\") was called after the service provider was built. Add every entity before builder.Build().");
        }

        var module = _entries.FirstOrDefault(e => e.IsBuiltIn && string.Equals(e.Id, AdminEntityCatalog.ModuleId, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The built-in module 'entities' is not registered.");
        var usable = AdminEntityCatalog.IsValidKey(entity.Key) && !_entities.Any(e => string.Equals(e.Key, entity.Key, StringComparison.Ordinal));
        _entities.Add(entity);
        if (!usable)
        {
            return;
        }

        if (entity.MenuGroup is null && module.MenuGroups.Count == 0)
        {
            module.MenuGroups.Add(new AdminMenuGroupDefinition(AdminEntityCatalog.ModuleId, "MenuEntities", Icons.Material.Outlined.Storage, EntitiesGroupOrder, module.Id));
        }

        foreach (var (operation, verb, description, grantTo, sensitive) in AdminEntityVerbs.All)
        {
            if (!entity.Has(operation))
            {
                continue;
            }

            var (roles, isSensitive) = entity.PermissionOverrides.TryGetValue(operation, out var custom) ? custom : (grantTo, sensitive);
            module.Permissions.Add(new AdminPermissionDefinition(entity.Permission(verb), module.Id, description, roles, isSensitive)
            {
                DescriptionArgument = entity.DisplayName,
                DescriptionArgumentStrings = entity.Strings,
            });
        }

        foreach (var action in AdminEntityActions.For(entity))
        {
            module.Actions.Add(AdminModuleBuilder.Registration(action, module.Id));
        }

        module.MenuLinks.Add(new AdminMenuLinkDefinition(
            AdminEntityCatalog.ModuleId + "/" + entity.Key,
            entity.DisplayName,
            entity.Strings,
            entity.MenuGroup ?? AdminEntityCatalog.ModuleId,
            entity.Icon ?? Icons.Material.Outlined.TableRows,
            entity.Order,
            entity.Permission(AdminEntityVerbs.Read)));
    }

    /// <summary>Freezes the set and returns its entries.</summary>
    public IReadOnlyList<AdminModuleEntry> Freeze()
    {
        IsFrozen = true;
        return _entries;
    }
}
