using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AdminKit.Data;

/// <summary>
/// Applies the AdminKit migrations on the migration connection and, when a role is given, grants
/// that runtime role the data rights on schema <c>admin</c>. Used by <c>admin-kit migrate</c> and
/// by <see cref="AdminKitOptions.ApplyMigrationsOnStart"/>.
/// </summary>
internal sealed partial class AdminKitMigrator(
    IOptions<AdminKitOptions> options,
    ILoggerFactory loggerFactory,
    ILogger<AdminKitMigrator> logger)
{
    /// <summary>
    /// The key of the transaction-level advisory lock that serializes the grant. Two hosts that
    /// start together grant on the same objects, and concurrent GRANT statements on one object fail
    /// with "tuple concurrently updated". The value is the ASCII text "AdmnKitG" as a 64-bit
    /// integer; it never changes, so that every AdminKit version takes the same lock.
    /// </summary>
    internal const long GrantLockKey = 0x41646D6E4B697447;

    /// <summary>
    /// The key of the session-level advisory lock that serializes the migrations of hosts that
    /// start together. EF Core locks the history table only per migration transaction, so with
    /// more than one pending migration a second host can start the next migration at the same
    /// time. The value is the ASCII text "AdmnKitM" as a 64-bit integer; it never changes.
    /// </summary>
    internal const long MigrateLockKey = 0x41646D6E4B69744D;

    // The role name is never part of the SQL text. It goes in as a parameter, and format('%I')
    // quotes it as one identifier. The DO block rejects PUBLIC and pg_* again. The runtime role gets
    // no rights on the migrations history table: a row change there would make a later migration
    // run again or be skipped. The table grant gives UPDATE on admin.audit_entries again on every
    // run, so the REVOKE follows it: the runtime role keeps SELECT, INSERT and DELETE there (the
    // guard trigger allows a DELETE only of an entry older than 90 days).
    private const string GrantSql = """
        SELECT pg_advisory_xact_lock(@lock_key);
        SELECT set_config('adminkit.grant_to', @role, true);
        DO $grant$
        DECLARE
          role_name text := current_setting('adminkit.grant_to');
        BEGIN
          IF lower(role_name) = 'public' OR lower(role_name) LIKE 'pg\_%' THEN
            RAISE EXCEPTION 'AdminKit does not grant rights to role %', role_name;
          END IF;
          EXECUTE format('GRANT USAGE ON SCHEMA admin TO %I', role_name);
          EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA admin TO %I', role_name);
          EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA admin TO %I', role_name);
          EXECUTE format('REVOKE ALL ON admin.__migrations_history FROM %I', role_name);
          EXECUTE format('REVOKE UPDATE, TRUNCATE, REFERENCES, TRIGGER ON admin.audit_entries FROM %I', role_name);
        END
        $grant$;
        """;

    // One row when the role exists: is it the connection's own role; does it own schema admin or
    // the history table; and can it act as the owner: a superuser, or a member of the migration
    // role or of an owner, or a role with CREATEROLE (it could disable the audit triggers; on
    // PostgreSQL 15 and earlier CREATEROLE can grant itself the owner role). MEMBER, not USAGE: a
    // member without INHERIT can still SET ROLE to the owner.
    private const string GrantRoleSql = """
        SELECT r.rolname = current_user,
               EXISTS (SELECT 1 FROM pg_namespace n WHERE n.nspname = 'admin' AND n.nspowner = r.oid)
               OR EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                          WHERE n.nspname = 'admin' AND c.relname = '__migrations_history' AND c.relowner = r.oid),
               r.rolsuper OR r.rolcreaterole
               OR pg_has_role(r.oid, current_user, 'MEMBER')
               OR EXISTS (SELECT 1 FROM pg_namespace n WHERE n.nspname = 'admin' AND pg_has_role(r.oid, n.nspowner, 'MEMBER'))
               OR EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                          WHERE n.nspname = 'admin' AND c.relname IN ('__migrations_history', 'audit_entries')
                            AND pg_has_role(r.oid, c.relowner, 'MEMBER'))
        FROM pg_roles r
        WHERE r.rolname = @role
        """;

    /// <summary>Applies the pending migrations, then grants the runtime rights to <paramref name="grantTo"/> when it is set.</summary>
    /// <exception cref="ArgumentException">The role name is not allowed.</exception>
    /// <exception cref="InvalidOperationException">The role does not exist.</exception>
    /// <exception cref="GrantRoleRejectedException">
    /// The role is the migration role or owns schema <c>admin</c>, or it is a superuser, has
    /// <c>CREATEROLE</c> or is a member of the owner role (it could disable the audit triggers).
    /// </exception>
    public async Task MigrateAsync(string? grantTo, CancellationToken cancellationToken)
    {
        var value = options.Value;
        var connectionString = value.MigrationsConnectionString ?? value.ConnectionString
            ?? throw new InvalidOperationException("AdminKit has no database connection. Call o.UseNpgsql(connectionString).");

        if (grantTo is not null)
        {
            if (RoleName.Validate(grantTo) is { } error)
            {
                throw new ArgumentException($"The role '{grantTo}' is not allowed: {error}", nameof(grantTo));
            }

            await CheckGrantRoleAsync(connectionString, grantTo, cancellationToken).ConfigureAwait(false);
        }

        await MigrateWithLockAsync(connectionString, cancellationToken).ConfigureAwait(false);

        LogMigrated(logger);

        if (grantTo is not null)
        {
            await GrantRuntimeRightsAsync(connectionString, grantTo, cancellationToken).ConfigureAwait(false);
            LogGranted(logger, grantTo);
        }
    }

    // The lock is held on its own connection for the whole migration and released in finally (a
    // closed connection releases it too).
    private async Task MigrateWithLockAsync(string connectionString, CancellationToken cancellationToken)
    {
        var lockConnection = new NpgsqlConnection(connectionString);
        await using (lockConnection.ConfigureAwait(false))
        {
            await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteLockAsync(lockConnection, "SELECT pg_advisory_lock(@lock_key)", cancellationToken).ConfigureAwait(false);
            try
            {
                var context = new AdminKitDbContext(AdminKitDbContextOptions.Create(
                    b => b.UseNpgsql(connectionString, AdminKitDbContextOptions.ConfigureNpgsql), loggerFactory));
                await using (context.ConfigureAwait(false))
                {
                    await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                await ExecuteLockAsync(lockConnection, "SELECT pg_advisory_unlock(@lock_key)", CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task ExecuteLockAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(sql, connection);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("lock_key", MigrateLockKey);

            // No command timeout: a host waits for the whole migration of another host, which
            // can take longer than the default 30 seconds. Cancellation still ends the wait.
            command.CommandTimeout = 0;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // Runs before the migration, so a rejected role leaves the database unchanged.
    private static async Task CheckGrantRoleAsync(string connectionString, string role, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = new NpgsqlCommand(GrantRoleSql, connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("role", role);
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        throw new InvalidOperationException($"The role '{role}' does not exist. Create the runtime role first, or check the name (it is case-sensitive).");
                    }

                    if (reader.GetBoolean(0) || reader.GetBoolean(1))
                    {
                        throw new GrantRoleRejectedException(
                            $"The role '{role}' is the migration role or owns schema admin. It needs no grant. Grant to a separate runtime role, or leave out the grant when one role does both.");
                    }

                    if (reader.GetBoolean(2))
                    {
                        throw new GrantRoleRejectedException(
                            $"The role '{role}' is a superuser, has CREATEROLE or is a member of the owner role of schema admin; it can disable the audit triggers. Use a runtime role without these rights.");
                    }
                }
            }
        }
    }

    private static async Task GrantRuntimeRightsAsync(string connectionString, string role, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var command = new NpgsqlCommand(GrantSql, connection, transaction);
                await using (command.ConfigureAwait(false))
                {
                    command.Parameters.AddWithValue("lock_key", GrantLockKey);
                    command.Parameters.AddWithValue("role", role);
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 10, Level = LogLevel.Information, Message = "AdminKit migrations are applied.")]
    private static partial void LogMigrated(ILogger logger);

    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "AdminKit granted the runtime rights on schema admin to role '{Role}'.")]
    private static partial void LogGranted(ILogger logger, string role);
}
