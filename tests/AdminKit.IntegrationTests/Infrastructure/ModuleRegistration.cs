using AdminKit.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>Adds a module where a test has only the services (for example in <c>ConfigureTestServices</c>).</summary>
internal static class ModuleRegistration
{
    public static IServiceCollection AddAdminModule(this IServiceCollection services, IAdminModule module)
    {
        var set = (AdminModuleSet)services.Single(d => d.ServiceType == typeof(AdminModuleSet)).ImplementationInstance!;
        set.Add(module);
        return services;
    }
}
