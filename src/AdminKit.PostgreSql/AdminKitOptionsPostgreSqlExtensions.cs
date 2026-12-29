using AdminKit;
using AdminKit.Data;

// The namespace of AddAdminKit, so that a host needs no new using (ADR-0012).
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Selects PostgreSQL as the AdminKit database.</summary>
public static class AdminKitOptionsPostgreSqlExtensions
{
    /// <summary>Sets the PostgreSQL connection string that AdminKit uses at run time. Call one database method.</summary>
    /// <param name="options">The AdminKit options.</param>
    /// <param name="connectionString">An Npgsql connection string to the host's database.</param>
    /// <returns>The options.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is null, empty or white space.</exception>
    /// <exception cref="InvalidOperationException">Another database was selected already, or the AdminKit packages have different versions.</exception>
    public static AdminKitOptions UsePostgreSql(this AdminKitOptions options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.UseDatabase(PostgreSqlDialect.Instance, connectionString);
    }
}
