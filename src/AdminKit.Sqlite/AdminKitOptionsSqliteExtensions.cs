using AdminKit;
using AdminKit.Data;

// The namespace of AddAdminKit, so that a host needs no new using (ADR-0012).
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Selects SQLite as the AdminKit database, for small or local hosts. SQLite has no roles, so it
/// cannot stop a process that can write the database file from changing the audit log.
/// </summary>
public static class AdminKitOptionsSqliteExtensions
{
    /// <summary>Sets the SQLite connection string that AdminKit uses at run time. Call one database method.</summary>
    /// <param name="options">The AdminKit options.</param>
    /// <param name="connectionString">A Microsoft.Data.Sqlite connection string, for example <c>Data Source=app.db</c>.</param>
    /// <returns>The options.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is null, empty or white space.</exception>
    /// <exception cref="InvalidOperationException">Another database was selected already, or the AdminKit packages have different versions.</exception>
    public static AdminKitOptions UseSqlite(this AdminKitOptions options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.UseDatabase(SqliteDialect.Instance, connectionString);
    }
}
