using System.Data.Common;
using System.Linq.Expressions;
using System.Net;
using AdminKit.Audit;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace AdminKit.Data;

/// <summary>
/// PostgreSQL 16 and later: the behaviour and the SQL of AdminKit 0.4.0 (ADR-0012). The migrations of
/// this assembly have the IDs of 0.4.0, so an existing database needs no migration.
/// </summary>
internal sealed class PostgreSqlDialect : AdminDbDialect
{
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

    // A catalog lookup, not to_regclass: to_regclass fails without USAGE on schema admin (a runtime
    // role that never got a grant). An insert needs USAGE on the schema and INSERT on the table.
    // MEMBER, not USAGE, for the owner: a member without INHERIT can still SET ROLE to the owner.
    // CREATEROLE counts as owner rights (on PostgreSQL 15 and earlier it can grant itself the owner).
    private const string RightsSql = """
        SELECT c.oid IS NOT NULL,
               c.oid IS NOT NULL AND has_schema_privilege(c.relnamespace, 'USAGE') AND has_table_privilege(c.oid, 'INSERT'),
               c.oid IS NOT NULL AND has_table_privilege(c.oid, 'UPDATE'),
               c.oid IS NOT NULL AND pg_has_role(current_user, c.relowner, 'MEMBER'),
               (SELECT rolsuper OR rolcreaterole FROM pg_roles WHERE rolname = current_user)
        FROM (SELECT 1) one
        LEFT JOIN (pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'admin')
          ON c.relname = 'audit_entries' AND c.relkind IN ('r', 'p')
        """;

    private static PostgreSqlDialect? _instance;

    /// <summary>The dialect. Made on first use, so a version difference throws to the caller.</summary>
    internal static PostgreSqlDialect Instance => _instance ??= new PostgreSqlDialect();

    internal override string Name => "PostgreSQL";

    internal override string OptionsMethod => "UsePostgreSql";

    internal override string ConnectionStringName => "Npgsql";

    internal override DbDataSource CreateDataSource(string connectionString) => NpgsqlDataSource.Create(connectionString);

    internal override DbConnection CreateConnection(string connectionString) => new NpgsqlConnection(connectionString);

    internal override bool IsConnectionString(string value)
    {
        try
        {
            _ = new NpgsqlConnectionStringBuilder(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal override string? UserName(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString).Username;

    internal override void UseProvider(DbContextOptionsBuilder builder, DbConnection connection) => builder.UseNpgsql(connection, Configure);

    internal override void UseProvider(DbContextOptionsBuilder builder, DbDataSource dataSource) => builder.UseNpgsql(dataSource, Configure);

    internal override void UseProvider(DbContextOptionsBuilder builder, string connectionString) => builder.UseNpgsql(connectionString, Configure);

    internal override void ConfigureModel(ModelBuilder builder)
    {
        builder.Entity<AdminSetting>().Property(s => s.Value).HasColumnType("jsonb");
        builder.Entity<AdminFeatureFlagOverride>().Property(f => f.ValueSchema).HasColumnType("jsonb");
        builder.Entity<AdminQuizStep>().Property(s => s.Payload).HasColumnType("jsonb");
        builder.Entity<AdminQuizSnapshot>().Property(s => s.Content).HasColumnType("jsonb");
        builder.Entity<AdminQuizSession>().Property(s => s.Answers).HasColumnType("jsonb");
        builder.Entity<AdminChallengeDay>().Property(d => d.Payload).HasColumnType("jsonb");
        builder.Entity<AdminChallengeSnapshot>().Property(s => s.Content).HasColumnType("jsonb");
        builder.Entity<DataProtectionKey>().Property(k => k.Id).UseIdentityAlwaysColumn();
        builder.Entity<AdminAuditEntryRow>(audit =>
        {
            audit.ToTable(t => t.HasCheckConstraint("ck_audit_entries_action", $"action ~ '{AdminAuditValues.ActionPattern}'"));

            // No code path sets the ID (no OVERRIDING SYSTEM VALUE), and the insert trigger sets the
            // time. EF Core reads both back with RETURNING.
            audit.Property(e => e.Id).UseIdentityAlwaysColumn();
            audit.Property(e => e.OccurredAt).HasDefaultValueSql("now()");
            audit.Property(e => e.Ip).HasColumnType("inet");
            audit.Property(e => e.Before).HasColumnType("jsonb");
            audit.Property(e => e.After).HasColumnType("jsonb");
        });
    }

    internal override IQueryable<T> ForUpdate<T>(DbContext context, params (string Column, object Value)[] filters)
    {
        // The names come from the model; the values are parameters.
        var sql = AdminTables.Select<T>(context, filters, suffix: " FOR UPDATE");
        return context.Set<T>().FromSqlRaw(sql, AdminTables.Values(filters));
    }

    internal override Task<DateTimeOffset> AuditCutoffAsync(DbContext context, int days, CancellationToken cancellationToken) =>
        // now() is the transaction start: the cutoff in the entry is the one of the delete.
        context.Database.SqlQuery<DateTimeOffset>($"SELECT now() - make_interval(days => {days}) AS \"Value\"").SingleAsync(cancellationToken);

    internal override Expression<Func<AdminAuditEntryRow, bool>> AuditCursor(DateTimeOffset at, long id, bool newer) =>
        // A row value comparison: one range scan of the index (occurred_at, id).
        newer
            ? e => EF.Functions.GreaterThan(ValueTuple.Create(e.OccurredAt, e.Id), ValueTuple.Create(at, id))
            : e => EF.Functions.LessThan(ValueTuple.Create(e.OccurredAt, e.Id), ValueTuple.Create(at, id));

    internal override IQueryable<AdminAuditEntryRow> WhereIpIn(DbContext context, IQueryable<AdminAuditEntryRow> query, IPNetwork network)
    {
        // An IPv4 network also matches the IPv4-mapped IPv6 form of older rows: inet does not treat them as equal.
        var mapped = network.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            ? new IPNetwork(network.BaseAddress.MapToIPv6(), network.PrefixLength + AdminAuditIpFilter.MappedPrefix)
            : network;
        return query.Where(e => e.Ip != null && (EF.Functions.ContainedByOrEqual(e.Ip, network) || EF.Functions.ContainedByOrEqual(e.Ip, mapped)));
    }

    internal override async Task<bool> LockSessionAsync(DbConnection connection, AdminLock adminLock, bool wait, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(wait ? "SELECT pg_advisory_lock(@key)" : "SELECT pg_try_advisory_lock(@key)", (NpgsqlConnection)connection);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("key", adminLock.Key);

            // No command timeout: a host waits for the whole migration of another host, which can
            // take longer than the default 30 seconds. Cancellation still ends the wait.
            command.CommandTimeout = 0;
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return wait || result is true;
        }
    }

    internal override async Task UnlockSessionAsync(DbConnection connection, AdminLock adminLock, CancellationToken cancellationToken)
    {
        // A session lock stays on the pooled connection until it is released.
        var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", (NpgsqlConnection)connection);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("key", adminLock.Key);
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal override Task LockTransactionAsync(DbContext context, AdminLock adminLock, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({adminLock.Key})", cancellationToken);

    internal override string? ValidateRuntimeRole(string role) => RoleName.Validate(role);

    // Runs before the migration, so a rejected role leaves the database unchanged.
    internal override async Task CheckRuntimeRoleAsync(string connectionString, string role, CancellationToken cancellationToken)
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

    internal override async Task GrantRuntimeRightsAsync(string connectionString, string role, CancellationToken cancellationToken)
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
                    command.Parameters.AddWithValue("lock_key", AdminLock.Grant.Key);
                    command.Parameters.AddWithValue("role", role);
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal override async Task<AdminAuditRights> ReadAuditRightsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = RightsSql;
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                return new AdminAuditRights(
                    Exists: reader.GetBoolean(0),
                    CanInsert: reader.GetBoolean(1),
                    CanUpdate: reader.GetBoolean(2),
                    OwnerRights: reader.GetBoolean(3) || reader.GetBoolean(4));
            }
        }
    }

    /// <summary>The history table in schema <c>admin</c> and the migrations of this assembly.</summary>
    private static void Configure(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(AdminKitDbContext.MigrationsHistoryTable, AdminKitDbContext.Schema)
            .MigrationsAssembly(typeof(PostgreSqlDialect).Assembly.GetName().Name);
}
