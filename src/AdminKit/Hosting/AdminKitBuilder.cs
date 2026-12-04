using AdminKit.Modules;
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
}
