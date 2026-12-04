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

    // The role name is never part of the SQL text. It goes in as a parameter, and format('%I')
    // quotes it as one identifier. The DO block rejects PUBLIC and pg_* again. The runtime role gets
    // no rights on the migrations history table: a row change there would make a later migration
    // run again or be skipped.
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
        END
        $grant$;
        """;

    private const string RoleExistsSql = "SELECT 1 FROM pg_roles WHERE rolname = @role";

    /// <summary>Applies the pending migrations, then grants the runtime rights to <paramref name="grantTo"/> when it is set.</summary>
    /// <exception cref="ArgumentException">The role name is not allowed.</exception>
    /// <exception cref="InvalidOperationException">The role does not exist.</exception>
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

            await EnsureRoleExistsAsync(connectionString, grantTo, cancellationToken).ConfigureAwait(false);
        }

        var context = new AdminKitDbContext(AdminKitDbContextOptions.Create(
            b => b.UseNpgsql(connectionString, AdminKitDbContextOptions.ConfigureNpgsql), loggerFactory));
        await using (context.ConfigureAwait(false))
        {
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        LogMigrated(logger);

        if (grantTo is not null)
        {
            await GrantRuntimeRightsAsync(connectionString, grantTo, cancellationToken).ConfigureAwait(false);
            LogGranted(logger, grantTo);
        }
    }

    private static async Task EnsureRoleExistsAsync(string connectionString, string role, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = new NpgsqlCommand(RoleExistsSql, connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("role", role);
                if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
                {
                    throw new InvalidOperationException($"The role '{role}' does not exist. Create the runtime role first, or check the name (it is case-sensitive).");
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
