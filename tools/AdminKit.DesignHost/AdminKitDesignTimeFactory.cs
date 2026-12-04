using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AdminKit.DesignHost;

/// <summary>
/// Creates the context for <c>dotnet ef migrations add</c>. The tools do not connect to a database
/// to add a migration, so the connection string has no credentials.
/// </summary>
internal sealed class AdminKitDesignTimeFactory : IDesignTimeDbContextFactory<AdminKitDbContext>
{
    public AdminKitDbContext CreateDbContext(string[] args) =>
        new(AdminKitDbContextOptions.Create(
            b => b.UseNpgsql("Host=localhost;Database=adminkit_design", AdminKitDbContextOptions.ConfigureNpgsql),
            loggerFactory: null));
}
