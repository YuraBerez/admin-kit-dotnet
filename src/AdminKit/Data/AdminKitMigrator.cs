using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Data;

/// <summary>
/// Applies the AdminKit migrations on the migration connection and, when a role is given, grants
/// that runtime role the data rights on the AdminKit tables. Used by <c>admin-kit migrate</c> and
/// by <see cref="AdminKitOptions.ApplyMigrationsOnStart"/>. The database-specific work (the lock,
/// the role check and the grant) is in the <see cref="AdminDbDialect"/>.
/// </summary>
internal sealed partial class AdminKitMigrator(
    IOptions<AdminKitOptions> options,
    ILoggerFactory loggerFactory,
    ILogger<AdminKitMigrator> logger)
{
    /// <summary>
    /// The key of the transaction-level advisory lock that serializes the grant on PostgreSQL. Two
    /// hosts that start together grant on the same objects, and concurrent GRANT statements on one
    /// object fail with "tuple concurrently updated". The value is the ASCII text "AdmnKitG" as a
    /// 64-bit integer; it never changes, so that every AdminKit version takes the same lock.
    /// </summary>
    internal const long GrantLockKey = 0x41646D6E4B697447;

    /// <summary>
    /// The key of the session-level lock that serializes the migrations of hosts that start
    /// together. EF Core locks the history table only per migration transaction, so with more than
    /// one pending migration a second host can start the next migration at the same time. The value
    /// is the ASCII text "AdmnKitM" as a 64-bit integer; it never changes.
    /// </summary>
    internal const long MigrateLockKey = 0x41646D6E4B69744D;

    /// <summary>Applies the pending migrations, then grants the runtime rights to <paramref name="grantTo"/> when it is set.</summary>
    /// <exception cref="ArgumentException">The role name is not allowed, or the database has no roles.</exception>
    /// <exception cref="InvalidOperationException">The role does not exist.</exception>
    /// <exception cref="GrantRoleRejectedException">
    /// The role is the migration role or owns the AdminKit schema, or it has rights that can
    /// disable the audit guard (PostgreSQL: superuser, <c>CREATEROLE</c>, member of the owner; SQL
    /// Server: owner rights, <c>ALTER</c>, <c>CONTROL</c>, <c>TAKE OWNERSHIP</c>, <c>IMPERSONATE</c>).
    /// </exception>
    public async Task MigrateAsync(string? grantTo, CancellationToken cancellationToken)
    {
        var value = options.Value;
        var dialect = AdminKitDataSource.DialectOf(value);
        var connectionString = value.MigrationsConnectionString ?? value.ConnectionString
            ?? throw new InvalidOperationException(Hosting.AdminKitOptionsValidator.NoDatabase);

        if (grantTo is not null)
        {
            if (!dialect.HasRoles)
            {
                throw new ArgumentException($"{dialect.Name} has no database roles; migrate without a grant.", nameof(grantTo));
            }

            if (dialect.ValidateRuntimeRole(grantTo) is { } error)
            {
                throw new ArgumentException($"The role '{grantTo}' is not allowed: {error}", nameof(grantTo));
            }

            await dialect.CheckRuntimeRoleAsync(connectionString, grantTo, cancellationToken).ConfigureAwait(false);
        }

        await MigrateWithLockAsync(dialect, connectionString, cancellationToken).ConfigureAwait(false);

        LogMigrated(logger);

        if (grantTo is not null)
        {
            await dialect.GrantRuntimeRightsAsync(connectionString, grantTo, cancellationToken).ConfigureAwait(false);
            LogGranted(logger, grantTo);
        }
    }

    // The lock is held on its own connection for the whole migration and released in finally (a
    // closed connection releases it too).
    private async Task MigrateWithLockAsync(AdminDbDialect dialect, string connectionString, CancellationToken cancellationToken)
    {
        var lockConnection = dialect.CreateConnection(connectionString);
        await using (lockConnection.ConfigureAwait(false))
        {
            await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await dialect.LockSessionAsync(lockConnection, AdminLock.Migrate, wait: true, cancellationToken).ConfigureAwait(false);
            try
            {
                var context = new AdminKitDbContext(AdminKitDbContextOptions.Create(dialect, connectionString, loggerFactory));
                await using (context.ConfigureAwait(false))
                {
                    await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                await dialect.UnlockSessionAsync(lockConnection, AdminLock.Migrate, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 10, Level = LogLevel.Information, Message = "AdminKit migrations are applied.")]
    private static partial void LogMigrated(ILogger logger);

    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "AdminKit granted the runtime rights on the AdminKit tables to role '{Role}'.")]
    private static partial void LogGranted(ILogger logger, string role);
}
