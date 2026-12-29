using System.Data;
using System.Data.Common;
using System.Net;
using AdminKit.Audit;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AdminKit.Data;

/// <summary>
/// SQL Server 2019 and later, and Azure SQL Database (ADR-0012). Row locks are <c>UPDLOCK, ROWLOCK</c>,
/// session and transaction locks are application locks (<c>sp_getapplock</c>), the audit guard is T-SQL
/// triggers plus <c>DENY</c> for the runtime user, and the rights checks read the effective permissions.
/// </summary>
internal sealed class SqlServerDialect : AdminDbDialect
{
    /// <summary>Ordinal and case-sensitive, as the PostgreSQL default for key strings.</summary>
    internal const string BinaryCollation = "Latin1_General_100_BIN2";

    /// <summary>The longest SQL Server user name (<c>sysname</c>).</summary>
    internal const int MaxUserNameLength = 128;

    /// <summary>The error number of the audit guard triggers.</summary>
    internal const int GuardError = 50001;

    /// <summary>The empty table whose foreign key stops <c>TRUNCATE</c> of the audit table.</summary>
    internal const string TruncateGuardTable = "audit_truncate_guard";

    // The rights that can switch off the audit guard or make the user the owner, evaluated for the
    // current (impersonated) user: on the audit table, on schema admin, IMPERSONATE on the schema
    // owner, the migration user and dbo, and database-wide rights and roles. HAS_PERMS_BY_NAME gives
    // the effective right (also through roles and groups); null (no such securable) counts as no.
    private const string OwnerRightsSql = """
        CASE WHEN ISNULL(HAS_PERMS_BY_NAME(N'admin.audit_entries', N'OBJECT', N'ALTER'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N'admin.audit_entries', N'OBJECT', N'CONTROL'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N'admin.audit_entries', N'OBJECT', N'TAKE OWNERSHIP'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N'admin', N'SCHEMA', N'ALTER'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N'admin', N'SCHEMA', N'CONTROL'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N'admin', N'SCHEMA', N'TAKE OWNERSHIP'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(@owner, N'USER', N'IMPERSONATE'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(@me, N'USER', N'IMPERSONATE'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N'dbo', N'USER', N'IMPERSONATE'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(NULL, N'DATABASE', N'CONTROL'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(NULL, N'DATABASE', N'ALTER ANY SCHEMA'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(NULL, N'DATABASE', N'ALTER ANY ROLE'), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(NULL, N'DATABASE', N'ALTER ANY USER'), 0) = 1
              OR ISNULL(IS_ROLEMEMBER(N'db_owner'), 0) = 1
              OR ISNULL(IS_ROLEMEMBER(N'db_ddladmin'), 0) = 1
              OR ISNULL(IS_ROLEMEMBER(N'db_securityadmin'), 0) = 1
             THEN 1 ELSE 0 END
        """;

    // One row: the user exists (a SQL, Windows or Entra user, not a role or a group, which cannot
    // be impersonated); it is the migration user, dbo or the owner of schema admin; it has owner
    // rights. The name is a parameter; EXECUTE AS gets it as an escaped literal in sp_executesql,
    // after the lookup proved that the user exists.
    private const string GrantRoleSql = $"""
        SET NOCOUNT ON;
        DECLARE @id int = (SELECT principal_id FROM sys.database_principals WHERE name = @role AND type IN ('S', 'U', 'E'));
        DECLARE @me sysname = USER_NAME();
        DECLARE @owner sysname = (SELECT USER_NAME(principal_id) FROM sys.schemas WHERE name = N'admin');
        DECLARE @self bit = CASE WHEN @role = @me OR @role = N'dbo' OR @role = @owner THEN 1 ELSE 0 END;
        DECLARE @rights bit = 0;
        IF @id IS NOT NULL AND @self = 0
        BEGIN
            DECLARE @sql nvarchar(max) = N'EXECUTE AS USER = N''' + REPLACE(@role, N'''', N'''''') + N'''; SELECT @r = '
                + N'{OwnerRightsSqlEscaped}' + N'; REVERT;';
            EXEC sp_executesql @sql, N'@me sysname, @owner sysname, @r bit OUTPUT', @me = @me, @owner = @owner, @r = @rights OUTPUT;
        END
        SELECT CAST(CASE WHEN @id IS NULL THEN 0 ELSE 1 END AS bit), @self, @rights;
        """;

    private const string OwnerRightsSqlEscaped = """
        CASE WHEN ISNULL(HAS_PERMS_BY_NAME(N''admin.audit_entries'', N''OBJECT'', N''ALTER''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N''admin.audit_entries'', N''OBJECT'', N''CONTROL''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N''admin.audit_entries'', N''OBJECT'', N''TAKE OWNERSHIP''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N''admin'', N''SCHEMA'', N''ALTER''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N''admin'', N''SCHEMA'', N''CONTROL''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N''admin'', N''SCHEMA'', N''TAKE OWNERSHIP''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(@owner, N''USER'', N''IMPERSONATE''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(@me, N''USER'', N''IMPERSONATE''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(N''dbo'', N''USER'', N''IMPERSONATE''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(NULL, N''DATABASE'', N''CONTROL''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(NULL, N''DATABASE'', N''ALTER ANY SCHEMA''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(NULL, N''DATABASE'', N''ALTER ANY ROLE''), 0) = 1
              OR ISNULL(HAS_PERMS_BY_NAME(NULL, N''DATABASE'', N''ALTER ANY USER''), 0) = 1
              OR ISNULL(IS_ROLEMEMBER(N''db_owner''), 0) = 1
              OR ISNULL(IS_ROLEMEMBER(N''db_ddladmin''), 0) = 1
              OR ISNULL(IS_ROLEMEMBER(N''db_securityadmin''), 0) = 1
             THEN 1 ELSE 0 END
        """;

    // The schema grant also covers the tables of later migrations. DENY wins over every GRANT, also
    // one through a role: no UPDATE on the audit log, no right on the history table (a changed row
    // there would make a later migration run again or be skipped), and no row in the truncate guard
    // (a row there would make each retention DELETE fail). The name goes through QUOTENAME.
    private const string GrantSql = """
        SET NOCOUNT ON;
        EXEC sp_getapplock @Resource = @lock, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = -1;
        DECLARE @user nvarchar(300) = QUOTENAME(@role);
        DECLARE @sql nvarchar(max) =
            N'GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[admin] TO ' + @user + N'; '
            + N'DENY UPDATE ON OBJECT::[admin].[audit_entries] TO ' + @user + N'; '
            + N'DENY SELECT, INSERT, UPDATE, DELETE ON OBJECT::[admin].[__migrations_history] TO ' + @user + N'; '
            + N'DENY INSERT, UPDATE, DELETE ON OBJECT::[admin].[audit_truncate_guard] TO ' + @user + N';';
        EXEC sp_executesql @sql;
        """;

    // The start check on the runtime connection: the current user's own rights. The migration user
    // is not known here, so IMPERSONATE is checked on the schema owner and dbo.
    private const string RightsSql = $"""
        SET NOCOUNT ON;
        DECLARE @me sysname = NULL;
        DECLARE @owner sysname = (SELECT USER_NAME(principal_id) FROM sys.schemas WHERE name = N'admin');
        SELECT CAST(CASE WHEN OBJECT_ID(N'admin.audit_entries') IS NULL THEN 0 ELSE 1 END AS bit),
               CAST(ISNULL(HAS_PERMS_BY_NAME(N'admin.audit_entries', N'OBJECT', N'INSERT'), 0) AS bit),
               CAST(ISNULL(HAS_PERMS_BY_NAME(N'admin.audit_entries', N'OBJECT', N'UPDATE'), 0) AS bit),
               CAST(CASE WHEN USER_NAME() = N'dbo' OR USER_NAME() = @owner THEN 1 ELSE {OwnerRightsSql} END AS bit);
        """;

    private static SqlServerDialect? _instance;

    /// <summary>The dialect. Made on first use, so a version difference throws to the caller.</summary>
    internal static SqlServerDialect Instance => _instance ??= new SqlServerDialect();

    internal override string Name => "SQL Server";

    internal override string OptionsMethod => "UseSqlServer";

    internal override string ConnectionStringName => "SQL Server";

    internal override DbDataSource CreateDataSource(string connectionString) => SqlClientFactory.Instance.CreateDataSource(connectionString);

    internal override DbConnection CreateConnection(string connectionString) => new SqlConnection(connectionString);

    internal override bool IsConnectionString(string value)
    {
        try
        {
            _ = new SqlConnectionStringBuilder(value);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    internal override string? UserName(string connectionString) =>
        new SqlConnectionStringBuilder(connectionString).UserID is { Length: > 0 } user ? user : null;

    internal override void UseProvider(DbContextOptionsBuilder builder, DbConnection connection) => builder.UseSqlServer(connection, Configure);

    // SqlClient pools by connection string, so the context and the AdminKit data source share the pool.
    internal override void UseProvider(DbContextOptionsBuilder builder, DbDataSource dataSource) => builder.UseSqlServer(dataSource.ConnectionString, Configure);

    internal override void UseProvider(DbContextOptionsBuilder builder, string connectionString) => builder.UseSqlServer(connectionString, Configure);

    // Microseconds, as PostgreSQL: an audit cursor round-trips, and the three databases agree.
    internal override void ConfigureConventions(ModelConfigurationBuilder builder) => builder.Properties<DateTimeOffset>().HavePrecision(6);

    internal override void ConfigureModel(ModelBuilder builder)
    {
        builder.Entity<AdminSetting>(setting =>
        {
            setting.ToTable(t => t.HasCheckConstraint("ck_settings_value_json", "ISJSON(value) = 1"));
            setting.Property(s => s.Key).HasMaxLength(200).UseCollation(BinaryCollation);
        });
        builder.Entity<AdminRole>(role =>
        {
            role.Property(r => r.NormalizedName).HasMaxLength(200);
            role.Property(r => r.Kind).HasMaxLength(20).UseCollation(BinaryCollation);
        });
        builder.Entity<AdminRolePermission>().Property(p => p.Permission).HasMaxLength(200).UseCollation(BinaryCollation);
        builder.Entity<AdminAccount>().Property(a => a.NormalizedEmail).HasMaxLength(256);
        builder.Entity<AdminInvitation>(invitation =>
        {
            invitation.Property(i => i.NormalizedEmail).HasMaxLength(256);
            invitation.Property(i => i.TokenHash).HasMaxLength(32);
        });
        builder.Entity<AdminToken>(token =>
        {
            token.Property(t => t.TokenHash).HasMaxLength(32);
            token.Property(t => t.Purpose).HasMaxLength(20).UseCollation(BinaryCollation);
        });
        builder.Entity<AdminRecoveryCode>().Property(c => c.CodeHash).HasMaxLength(32);
        builder.Entity<AdminMcpToken>().Property(t => t.TokenHash).HasMaxLength(32);
        builder.Entity<AdminFeatureFlagOverride>(flag =>
        {
            flag.ToTable(t => t.HasCheckConstraint("ck_feature_flag_overrides_value_schema_json", "value_schema IS NULL OR ISJSON(value_schema) = 1"));
            flag.Property(f => f.Key).UseCollation(BinaryCollation);
            flag.Property(f => f.Kind).UseCollation(BinaryCollation);
            flag.Property(f => f.ValueType).UseCollation(BinaryCollation);
        });
        builder.Entity<AdminQuiz>(quiz =>
        {
            quiz.Property(q => q.Key).UseCollation(BinaryCollation);
            quiz.Property(q => q.State).UseCollation(BinaryCollation);
        });
        builder.Entity<AdminQuizStep>(step =>
        {
            step.ToTable(t => t.HasCheckConstraint("ck_quiz_steps_payload_json", "ISJSON(payload) = 1"));
            step.Property(s => s.Type).UseCollation(BinaryCollation);
            step.Property(s => s.FieldKey).UseCollation(BinaryCollation);
        });
        builder.Entity<AdminQuizSnapshot>().ToTable(t => t.HasCheckConstraint("ck_quiz_snapshots_content_json", "ISJSON(content) = 1"));
        builder.Entity<AdminQuizSession>().ToTable(t => t.HasCheckConstraint("ck_quiz_sessions_answers_json", "ISJSON(answers) = 1"));
        builder.Entity<AdminChallengeProgram>(program =>
        {
            program.Property(p => p.Key).UseCollation(BinaryCollation);
            program.Property(p => p.State).UseCollation(BinaryCollation);
        });
        builder.Entity<AdminChallengeDay>(day =>
        {
            day.ToTable(t => t.HasCheckConstraint("ck_challenge_days_payload_json", "ISJSON(payload) = 1"));
            day.Property(d => d.ArtKey).UseCollation(BinaryCollation);
        });
        builder.Entity<AdminChallengeSnapshot>().ToTable(t => t.HasCheckConstraint("ck_challenge_snapshots_content_json", "ISJSON(content) = 1"));
        builder.Entity<AdminAuditEntryRow>(audit =>
        {
            audit.ToTable(t =>
            {
                // SQL Server 2019 has no regular expressions. This keeps the characters and the first
                // letter; the writer checks the full rule (two to four segments) before the insert.
                t.HasCheckConstraint("ck_audit_entries_action", $"action COLLATE {BinaryCollation} NOT LIKE '%[^a-z0-9_.]%' AND action COLLATE {BinaryCollation} LIKE '[a-z]%.[a-z]%' AND action NOT LIKE '%.' AND action NOT LIKE '%..%'");
                t.HasCheckConstraint("ck_audit_entries_before_json", "before IS NULL OR ISJSON(before) = 1");
                t.HasCheckConstraint("ck_audit_entries_after_json", "after IS NULL OR ISJSON(after) = 1");

                // EF Core reads the generated values with OUTPUT INTO a table variable when the
                // table has triggers.
                t.HasTrigger("audit_entries_insert");
                t.HasTrigger("audit_entries_update");
                t.HasTrigger("audit_entries_delete");
            });

            // An explicit ID needs IDENTITY_INSERT, which needs ALTER on the table; the runtime user has none.
            audit.Property(e => e.OccurredAt).HasDefaultValueSql("SYSUTCDATETIME()");
            audit.Property(e => e.Ip).HasConversion(AdminIpBytes.Converter).HasMaxLength(AdminIpBytes.Length);
            foreach (var key in new[] { nameof(AdminAuditEntryRow.ActorKind), nameof(AdminAuditEntryRow.ActorId), nameof(AdminAuditEntryRow.Action), nameof(AdminAuditEntryRow.Module), nameof(AdminAuditEntryRow.TargetType), nameof(AdminAuditEntryRow.TargetId), nameof(AdminAuditEntryRow.Outcome), nameof(AdminAuditEntryRow.CorrelationId) })
            {
                audit.Property(key).UseCollation(BinaryCollation);
            }
        });
    }

    internal override IQueryable<T> ForUpdate<T>(DbContext context, params (string Column, object Value)[] filters)
    {
        // UPDLOCK keeps the lock to the end of the transaction and reads the last committed row, also
        // with READ_COMMITTED_SNAPSHOT (the Azure SQL Database default). The names come from the model.
        var sql = AdminTables.Select<T>(context, filters, tableHint: " WITH (UPDLOCK, ROWLOCK)");
        return context.Set<T>().FromSqlRaw(sql, AdminTables.Values(filters));
    }

    internal override Task<DateTimeOffset> AuditCutoffAsync(DbContext context, int days, CancellationToken cancellationToken) =>
        context.Database.SqlQuery<DateTimeOffset>($"SELECT TODATETIMEOFFSET(DATEADD(day, -{days}, SYSUTCDATETIME()), 0) AS [Value]").SingleAsync(cancellationToken);

    internal override IQueryable<AdminAuditEntryRow> WhereIpIn(DbContext context, IQueryable<AdminAuditEntryRow> query, IPNetwork network) =>
        AdminIpBytes.WhereIn(context, query, network);

    internal override async Task<bool> LockSessionAsync(DbConnection connection, AdminLock adminLock, bool wait, CancellationToken cancellationToken)
    {
        var command = new SqlCommand(
            "DECLARE @result int; EXEC @result = sp_getapplock @Resource = @name, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = @timeout; SELECT @result;",
            (SqlConnection)connection);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 255) { Value = adminLock.Name });
            command.Parameters.Add(new SqlParameter("@timeout", SqlDbType.Int) { Value = wait ? -1 : 0 });

            // No command timeout: a host waits for the whole migration of another host. Cancellation still ends the wait.
            command.CommandTimeout = 0;
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result is int code && code >= 0;
        }
    }

    internal override async Task UnlockSessionAsync(DbConnection connection, AdminLock adminLock, CancellationToken cancellationToken)
    {
        var command = new SqlCommand("EXEC sp_releaseapplock @Resource = @name, @LockOwner = 'Session';", (SqlConnection)connection);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 255) { Value = adminLock.Name });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal override Task LockTransactionAsync(DbContext context, AdminLock adminLock, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlAsync(
            $"EXEC sp_getapplock @Resource = {adminLock.Name}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = -1",
            cancellationToken);

    internal override string? ValidateRuntimeRole(string role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return "the role name is empty.";
        }

        // A sysname has at most 128 characters; a longer parameter value would be cut and could
        // match another user. The check runs before any SQL.
        if (role.Length > MaxUserNameLength)
        {
            return $"the user name is longer than {MaxUserNameLength} characters, the SQL Server limit.";
        }

        if (role.ToUpperInvariant() is "PUBLIC" or "DBO" or "GUEST" or "SYS" or "INFORMATION_SCHEMA")
        {
            return $"'{role}' is a built-in principal; grant to a separate runtime user.";
        }

        return role.StartsWith("db_", StringComparison.OrdinalIgnoreCase)
            ? "names that start with 'db_' are the fixed database roles of SQL Server."
            : null;
    }

    // Runs before the migration, so a rejected user leaves the database unchanged.
    internal override async Task CheckRuntimeRoleAsync(string connectionString, string role, CancellationToken cancellationToken)
    {
        role = CheckedName(role);
        var connection = new SqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = new SqlCommand(GrantRoleSql, connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.Add(new SqlParameter("@role", SqlDbType.NVarChar, MaxUserNameLength) { Value = role });
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    if (!reader.GetBoolean(0))
                    {
                        throw new InvalidOperationException($"The database user '{role}' does not exist. Create the runtime user first (CREATE USER), or check the name.");
                    }

                    if (reader.GetBoolean(1))
                    {
                        throw new GrantRoleRejectedException(
                            $"The user '{role}' is the migration user, dbo or the owner of schema admin. It needs no grant. Grant to a separate runtime user, or leave out the grant when one user does both.");
                    }

                    if (reader.GetBoolean(2))
                    {
                        throw new GrantRoleRejectedException(
                            $"The user '{role}' has ALTER, CONTROL or TAKE OWNERSHIP on the audit table or schema admin, can impersonate an owner, or is in db_owner, db_ddladmin or db_securityadmin; it can disable the audit triggers. Use a runtime user without these rights.");
                    }
                }
            }
        }
    }

    internal override async Task GrantRuntimeRightsAsync(string connectionString, string role, CancellationToken cancellationToken)
    {
        role = CheckedName(role);
        var connection = new SqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var command = new SqlCommand(GrantSql, connection, transaction);
                await using (command.ConfigureAwait(false))
                {
                    command.Parameters.Add(new SqlParameter("@lock", SqlDbType.NVarChar, 255) { Value = AdminLock.Grant.Name });
                    command.Parameters.Add(new SqlParameter("@role", SqlDbType.NVarChar, MaxUserNameLength) { Value = role });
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
                return new AdminAuditRights(reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3));
            }
        }
    }

    // A second guard for a caller that skipped ValidateRuntimeRole: never let SqlClient cut the name.
    private static string CheckedName(string role) =>
        role.Length <= MaxUserNameLength ? role : throw new ArgumentException($"The user name is longer than {MaxUserNameLength} characters.", nameof(role));

    /// <summary>
    /// The history table in schema <c>admin</c>, the migrations of this assembly, and compatibility
    /// level 150 (SQL Server 2019), so that EF Core uses only what 2019 supports.
    /// </summary>
    private static void Configure(SqlServerDbContextOptionsBuilder sql) =>
        sql.MigrationsHistoryTable(AdminKitDbContext.MigrationsHistoryTable, AdminKitDbContext.Schema)
            .MigrationsAssembly(typeof(SqlServerDialect).Assembly.GetName().Name)
            .UseCompatibilityLevel(150);
}
