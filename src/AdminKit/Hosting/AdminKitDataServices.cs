using AdminKit.Data;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Hosting;

/// <summary>
/// The database access of AdminKit: the data source, the unit of work and the context factory. AddAdminKit
/// uses it, and so does a process that reads only the feature flags (ADR-0014).
/// </summary>
internal static class AdminKitDataServices
{
    public static void Add(IServiceCollection services)
    {
        services.AddSingleton<AdminKitDataSource>();
        services.AddSingleton<AdminUnitOfWork>();
        services.AddSingleton<IAdminUnitOfWork>(sp => sp.GetRequiredService<AdminUnitOfWork>());
        services.AddSingleton<AdminDbContextFactory>();
    }
}
