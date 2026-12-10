using System.Data.Common;
using System.Linq.Expressions;
using System.Net;
using AdminKit.Audit;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Data;

/// <summary>
/// The database-specific part of AdminKit (ADR-0012). The provider packages (<c>AdminKit.PostgreSql</c>,
/// <c>AdminKit.SqlServer</c>, <c>AdminKit.Sqlite</c>) each have one sealed subclass; the core has no
/// database driver. Internal: a provider package is a friend assembly with the same version.
/// </summary>
internal abstract class AdminDbDialect
{
    /// <summary>Checks that the provider package and the core have the same version.</summary>
    /// <exception cref="InvalidOperationException">The versions differ.</exception>
    protected AdminDbDialect()
    {
        var core = typeof(AdminDbDialect).Assembly.GetName().Version;
        var provider = GetType().Assembly.GetName().Version;
        if (core != provider)
        {
            throw new InvalidOperationException(
                $"{GetType().Assembly.GetName().Name} {provider} needs AdminKit {provider}, but AdminKit {core} is loaded. Install the same version of all AdminKit packages.");
        }
    }

    /// <summary>The database name for messages: "PostgreSQL", "SQL Server" or "SQLite".</summary>
    internal abstract string Name { get; }

    /// <summary>The name of the options method that selects this dialect, for messages.</summary>
    internal abstract string OptionsMethod { get; }

    /// <summary>False when the database has no roles: no <c>--grant-to</c> and no <c>MigrationsGrantTo</c>.</summary>
    internal virtual bool HasRoles => true;

    /// <summary>False when the database cannot stop a process with access from changing the audit log.</summary>
    internal virtual bool EnforcesAuditGuard => true;

    // Connections and contexts.

    /// <summary>Makes the data source of the runtime connections.</summary>
    internal abstract DbDataSource CreateDataSource(string connectionString);

    /// <summary>Makes a connection (not open) for the migration and grant work.</summary>
    internal abstract DbConnection CreateConnection(string connectionString);

    /// <summary>The name of the connection string format for messages, for example "Npgsql".</summary>
    internal abstract string ConnectionStringName { get; }

    /// <summary>True when the value is a valid connection string of this provider.</summary>
    internal abstract bool IsConnectionString(string value);

    /// <summary>The user name in the connection string, or null when it has none (integrated or token authentication).</summary>
    internal abstract string? UserName(string connectionString);

    /// <summary>Uses the provider on an open connection of a unit of work.</summary>
    internal abstract void UseProvider(DbContextOptionsBuilder builder, DbConnection connection);

    /// <summary>Uses the provider on the runtime data source (a context outside a unit of work).</summary>
    internal abstract void UseProvider(DbContextOptionsBuilder builder, DbDataSource dataSource);

    /// <summary>Uses the provider on a connection string (migrations, design time).</summary>
    internal abstract void UseProvider(DbContextOptionsBuilder builder, string connectionString);

    // Model.

    /// <summary>The conventions of this database (for example value converters for every property of a type).</summary>
    internal virtual void ConfigureConventions(ModelConfigurationBuilder builder)
    {
    }

    /// <summary>The settings of this database, after the shared model configuration.</summary>
    internal abstract void ConfigureModel(ModelBuilder builder);

    // Statements that LINQ cannot express.

    /// <summary>
    /// The rows of <typeparamref name="T"/> that match all filters (<c>column = value</c>, joined with
    /// <c>AND</c>), locked to the end of the transaction of the unit of work.
    /// </summary>
    internal abstract IQueryable<T> ForUpdate<T>(DbContext context, params (string Column, object Value)[] filters)
        where T : class;

    /// <summary>The database time minus <paramref name="days"/> days: the cutoff of the audit retention.</summary>
    internal abstract Task<DateTimeOffset> AuditCutoffAsync(DbContext context, int days, CancellationToken cancellationToken);

    /// <summary>The keyset condition of the audit page: rows after (newer) or before (older) the cursor.</summary>
    internal virtual Expression<Func<AdminAuditEntryRow, bool>> AuditCursor(DateTimeOffset at, long id, bool newer) =>
        newer
            ? e => e.OccurredAt > at || (e.OccurredAt == at && e.Id > id)
            : e => e.OccurredAt < at || (e.OccurredAt == at && e.Id < id);

    /// <summary>The audit rows whose IP address is in <paramref name="network"/>.</summary>
    internal abstract IQueryable<AdminAuditEntryRow> WhereIpIn(DbContext context, IQueryable<AdminAuditEntryRow> query, IPNetwork network);

    // Locks.

    /// <summary>
    /// Takes a session lock on an open connection. With <paramref name="wait"/>, it waits without a
    /// time limit (cancellation ends the wait); else it returns false when another session holds it.
    /// </summary>
    internal abstract Task<bool> LockSessionAsync(DbConnection connection, AdminLock adminLock, bool wait, CancellationToken cancellationToken);

    /// <summary>Releases a session lock of <see cref="LockSessionAsync"/>.</summary>
    internal abstract Task UnlockSessionAsync(DbConnection connection, AdminLock adminLock, CancellationToken cancellationToken);

    /// <summary>Takes a lock that the transaction of the context holds to its end.</summary>
    internal abstract Task LockTransactionAsync(DbContext context, AdminLock adminLock, CancellationToken cancellationToken);

    // Roles and rights.

    /// <summary>Null when the runtime role name is allowed, else the reason.</summary>
    internal virtual string? ValidateRuntimeRole(string role) =>
        string.IsNullOrWhiteSpace(role) ? "the role name is empty." : null;

    /// <summary>
    /// Checks the runtime role before the migration. Throws <see cref="InvalidOperationException"/>
    /// when it does not exist, and <see cref="GrantRoleRejectedException"/> when it must not get the grant.
    /// </summary>
    internal abstract Task CheckRuntimeRoleAsync(string connectionString, string role, CancellationToken cancellationToken);

    /// <summary>Grants the runtime role the data rights on the AdminKit tables.</summary>
    internal abstract Task GrantRuntimeRightsAsync(string connectionString, string role, CancellationToken cancellationToken);

    /// <summary>Reads the rights of the current user on the audit table, for the start check.</summary>
    internal abstract Task<AdminAuditRights> ReadAuditRightsAsync(DbConnection connection, CancellationToken cancellationToken);
}

/// <summary>A named database lock: <paramref name="Key"/> for PostgreSQL advisory locks, <paramref name="Name"/> for SQL Server application locks.</summary>
internal sealed record AdminLock(long Key, string Name)
{
    /// <summary>One migration run at a time ("AdmnKitM").</summary>
    public static readonly AdminLock Migrate = new(AdminKitMigrator.MigrateLockKey, "AdminKit.Migrate");

    /// <summary>One grant at a time ("AdmnKitG").</summary>
    public static readonly AdminLock Grant = new(AdminKitMigrator.GrantLockKey, "AdminKit.Grant");

    /// <summary>One code role sync at a time ("AdmnKitR").</summary>
    public static readonly AdminLock CodeRoles = new(Authorization.AdminCodeRoleSync.LockKey, "AdminKit.CodeRoles");

    /// <summary>One audit retention run at a time ("ADMKAUDT").</summary>
    public static readonly AdminLock AuditRetention = new(AdminAuditRetentionService.LockKey, "AdminKit.AuditRetention");

    /// <summary>One feature flag write at a time, so a rule cannot pass on old values (ADR-0014; "ADMKFLAG").</summary>
    public static readonly AdminLock FeatureFlags = new(0x41444D4B464C4147, "AdminKit.FeatureFlags");
}

/// <summary>The rights of the runtime user on the audit table.</summary>
/// <param name="Exists">The table exists.</param>
/// <param name="CanInsert">The user can insert rows.</param>
/// <param name="CanUpdate">The user has the update right (the guard still refuses it).</param>
/// <param name="OwnerRights">The user can switch off the guard (owner, member of the owner, or equal rights).</param>
internal sealed record AdminAuditRights(bool Exists, bool CanInsert, bool CanUpdate, bool OwnerRights);
