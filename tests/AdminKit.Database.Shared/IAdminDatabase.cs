using Microsoft.EntityFrameworkCore;

namespace AdminKit.Database.Tests;

/// <summary>
/// A test database server of one provider (ADR-0012). The shared suites in this folder run on each
/// provider through it; each provider test project has one implementation.
/// </summary>
public interface IAdminDatabase
{
    /// <summary>"PostgreSQL", "SQL Server" or "SQLite".</summary>
    string Name { get; }

    /// <summary>The database has roles or users with rights (no on SQLite).</summary>
    bool HasRoles { get; }

    /// <summary>Two write transactions can run at the same time (no on SQLite: one write lock for each file).</summary>
    bool ParallelWriters { get; }

    /// <summary>Makes a new, empty database and returns the connection string of its owner.</summary>
    Task<string> CreateDatabaseAsync();

    /// <summary>Selects the provider in the AdminKit options.</summary>
    void Use(AdminKitOptions options, string connectionString);

    /// <summary>Uses the provider for a host context of the tests.</summary>
    void UseHost(DbContextOptionsBuilder builder, string connectionString);
}
