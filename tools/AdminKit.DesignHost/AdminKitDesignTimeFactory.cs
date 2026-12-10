using AdminKit.Data;
using Microsoft.EntityFrameworkCore.Design;

namespace AdminKit.DesignHost;

/// <summary>
/// Creates the context for <c>dotnet ef migrations add</c>. The provider comes from the arguments after
/// <c>--</c>: <c>--provider postgresql|sqlserver|sqlite</c> (default <c>postgresql</c>). The tools do not
/// connect to a database to add a migration, so the connection strings have no credentials.
/// </summary>
internal sealed class AdminKitDesignTimeFactory : IDesignTimeDbContextFactory<AdminKitDbContext>
{
    public AdminKitDbContext CreateDbContext(string[] args)
    {
        var index = Array.IndexOf(args, "--provider");
        var provider = index >= 0 && index + 1 < args.Length ? args[index + 1] : "postgresql";
        var (dialect, connectionString) = provider.ToUpperInvariant() switch
        {
            "POSTGRESQL" => ((AdminDbDialect)PostgreSqlDialect.Instance, "Host=localhost;Database=adminkit_design"),
            "SQLSERVER" => (SqlServerDialect.Instance, "Server=localhost;Database=adminkit_design;TrustServerCertificate=true"),
            "SQLITE" => (SqliteDialect.Instance, "Data Source=adminkit_design.db"),
            _ => throw new ArgumentException($"Unknown provider '{provider}'. Use postgresql, sqlserver or sqlite."),
        };
        return new AdminKitDbContext(AdminKitDbContextOptions.Create(dialect, connectionString, loggerFactory: null));
    }
}
