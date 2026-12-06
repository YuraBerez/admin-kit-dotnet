using AdminKit.Entities;
using AdminKit.Modules;
using AdminKit.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit;

/// <summary>
/// Returned by <c>AddAdminKit</c>. Registers modules. Packages add extension methods to it, as
/// authentication handlers extend <c>AuthenticationBuilder</c>.
/// </summary>
public sealed class AdminKitBuilder
{
    private readonly AdminModuleSet _modules;

    internal AdminKitBuilder(IServiceCollection services, AdminModuleSet modules)
    {
        Services = services;
        _modules = modules;
    }

    /// <summary>The host's services.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Registers a module and calls its <see cref="IAdminModule.Configure"/> at once, exactly one
    /// time. The module rules are checked when the host starts.
    /// </summary>
    /// <typeparam name="TModule">The module type, with a public parameterless constructor.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">Configure threw (the inner exception), or the service provider is already built.</exception>
    public AdminKitBuilder AddModule<TModule>()
        where TModule : class, IAdminModule, new() => AddModule(new TModule());

    /// <summary>
    /// Registers a module instance (for example a module with settings) and calls its
    /// <see cref="IAdminModule.Configure"/> at once, exactly one time.
    /// </summary>
    /// <param name="module">The module.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">Configure threw (the inner exception), or the service provider is already built.</exception>
    public AdminKitBuilder AddModule(IAdminModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        _modules.Add(module);
        return this;
    }

    /// <summary>
    /// Registers an app user type and its store. It records at once, in the built-in module
    /// <c>users</c>: the permissions <c>users.&lt;key&gt;.read</c> and one per capability
    /// (<c>.edit</c>, <c>.change_email</c>, <c>.reset_password</c>, <c>.block</c>), the menu entry of
    /// the type in the group Users, and the pages <c>/users/&lt;key&gt;</c>. It registers
    /// <typeparamref name="TStore"/> as a keyed scoped <see cref="IAdminUserStore"/> with the key.
    /// The capabilities are the capability interfaces that <typeparamref name="TStore"/> implements.
    /// The rules are checked when the host starts.
    /// </summary>
    /// <typeparam name="TStore">The store; it must keep the type scope rule of <see cref="IAdminUserStore"/>.</typeparam>
    /// <param name="key">The user type key: <c>^[a-z][a-z0-9_]*$</c>, 1 to 40 characters, unique; not <c>admin</c>, <c>role</c>, <c>token</c>, <c>invitation</c> or <c>audit</c>.</param>
    /// <param name="configure">Sets the display name, the fields and the other options. It runs at once.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">Configure threw (the inner exception), or the service provider is already built.</exception>
    public AdminKitBuilder AddUserStore<TStore>(string key, Action<AdminUserTypeOptions> configure)
        where TStore : class, IAdminUserStore
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(configure);
        if (_modules.IsFrozen)
        {
            throw new InvalidOperationException(
                $"AddUserStore(\"{key}\") was called after the service provider was built. Add every user store before builder.Build().");
        }

        var options = new AdminUserTypeOptions();
        try
        {
            configure(options);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"AddUserStore(\"{key}\"): configure threw an exception. See the inner exception.", ex);
        }

        _modules.AddUserType(AdminUserType.Create(key, typeof(TStore), options));
        Services.AddKeyedScoped<IAdminUserStore, TStore>(key);
        return this;
    }

    /// <summary>
    /// Registers a host entity for the admin. It records at once, in the built-in module
    /// <c>entities</c>: one permission per enabled operation (<c>entities.&lt;key&gt;.read</c>,
    /// <c>.create</c>, <c>.update</c>, <c>.delete</c>, <c>.export</c>), the menu link of the entity
    /// (group Data, or <see cref="AdminEntityOptions{TEntity}.MenuGroup"/>), and the pages
    /// <c>/entities/&lt;key&gt;</c>. Every read resolves <typeparamref name="TContext"/> in a new DI
    /// scope, so <c>AddDbContext</c>, <c>AddDbContextPool</c> and <c>AddDbContextFactory</c> all work.
    /// AdminKit adds no table and no migration for the entity. With
    /// <see cref="AdminEntityOptions{TEntity}.UseHandler{THandler}"/> it also registers the handler as
    /// a keyed scoped <see cref="IAdminEntityHandler{TEntity}"/> with the key. The rules are checked
    /// when the host starts, also against the EF model of the context.
    /// </summary>
    /// <typeparam name="TContext">The host context that maps the entity.</typeparam>
    /// <typeparam name="TEntity">The entity type, with exactly one key property of type <see cref="Guid"/>, <see cref="int"/>, <see cref="long"/> or <see cref="string"/>.</typeparam>
    /// <param name="key">The entity key: <c>^[a-z][a-z0-9_]*$</c>, 1 to 40 characters, unique among the entities.</param>
    /// <param name="configure">Sets the display name, the columns, the fields and the other options. It runs at once.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">Configure threw (the inner exception), or the service provider is already built.</exception>
    public AdminKitBuilder AddEntity<TContext, TEntity>(string key, Action<AdminEntityOptions<TEntity>> configure)
        where TContext : DbContext
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(configure);
        if (_modules.IsFrozen)
        {
            throw new InvalidOperationException(
                $"AddEntity(\"{key}\") was called after the service provider was built. Add every entity before builder.Build().");
        }

        var options = new AdminEntityOptions<TEntity>();
        try
        {
            configure(options);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"AddEntity(\"{key}\"): configure threw an exception. See the inner exception.", ex);
        }

        _modules.AddEntity(new AdminEntity<TContext, TEntity>(key, options));
        if (options.HandlerType is { } handler)
        {
            Services.AddKeyedScoped(typeof(IAdminEntityHandler<TEntity>), key, handler);
        }

        return this;
    }
}
