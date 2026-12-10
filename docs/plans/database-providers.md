# Implementation plan: database provider packages (#86)

- Issue: #86 (database provider packages: PostgreSQL, SQL Server and SQLite).
- Status: IMPLEMENTED (plan review round 1, with the four fixes of the review: options namespace,
  SQL Server rights on the audit table, guard table rights, `LIKE` escape). Q1 to Q10 use their
  default. The differences from this plan are in section 16.
- Maintainer decisions: four symmetric packages. `AdminKit` is the provider-neutral core with no
  database driver. `AdminKit.PostgreSql` keeps the behaviour and the migrations of 0.4.0, so an
  existing database needs no migration. `AdminKit.SqlServer` supports SQL Server 2019 and later
  and Azure SQL Database, with the same guarantees. `AdminKit.Sqlite` is for small or local hosts;
  it cannot make the audit log immutable in the database, and the docs say so. Each provider
  package ships its own migration set. The break goes into the next minor (0.5.0) with migration
  steps.
- Decision record: [ADR-0012](../adr/0012-database-provider-packages.md) (ACCEPTED). It amends
  ADR-0003 ("PostgreSQL only") and ADR-0008 (new provider dependencies).

## 1. Package layout

| Package | Content | Dependencies |
|---|---|---|
| `AdminKit` (core, changed) | Everything of today, less the PostgreSQL code. The `AdminKitDbContext` (internal) with the provider-neutral model, the internal `AdminDbDialect` seam, the unit of work, all services and pages | `AdminKit.Abstractions`, MudBlazor, the QR encoder, `Microsoft.EntityFrameworkCore.Relational` 10.0.x. No `Npgsql` |
| `AdminKit.PostgreSql` (new) | `PostgreSqlDialect` (the SQL of 0.4.0, moved), the 0.4.0 migrations and snapshot (moved), `UseNpgsql` | `AdminKit` (exact version), `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.x |
| `AdminKit.SqlServer` (new) | `SqlServerDialect`, its own migrations, `UseSqlServer` | `AdminKit` (exact version), `Microsoft.EntityFrameworkCore.SqlServer` 10.0.x |
| `AdminKit.Sqlite` (new) | `SqliteDialect`, its own migrations, `UseSqlite` | `AdminKit` (exact version), `Microsoft.EntityFrameworkCore.Sqlite` 10.0.x (see Q5) |

`AdminKit.Abstractions`, `AdminKit.Identity` and `AdminKit.StoreBilling` do not change. They have
no database code (the inventory in section 3 found none).

Difference from the sibling EF Core store pattern: there, the host brings its EF Core provider,
because the model goes into the host's `DbContext`. AdminKit makes its own `DbContext` and its
own connection, so each provider package references its EF Core provider.

**Exact version.** A provider package uses internal members of the core. Pack writes the
dependency on `AdminKit` as `[x.y.z]` (a `Directory.Build.targets` target, set with
`<ExactProjectReferenceVersions>true</ExactProjectReferenceVersions>` in the three provider
projects). NuGet gives only warning NU1608 when a host forces another core version, so the
dialect constructor also compares its assembly version with the core assembly version and
throws `InvalidOperationException` ("install the same version of all AdminKit packages") at
`AddAdminKit`.

## 2. The seam

**Decision: an internal abstract class in the core, with `InternalsVisibleTo` for the three
provider assemblies.** Not a public type (Q1).

```csharp
// core: Data/AdminDbDialect.cs
internal abstract class AdminDbDialect
{
    internal abstract string Name { get; }                 // "PostgreSQL", "SQL Server", "SQLite" (messages)
    internal abstract string EfProviderName { get; }       // ProviderName of the EF Core provider
    internal abstract Assembly MigrationsAssembly { get; } // the provider package

    // Connection and context.
    internal abstract DbDataSource CreateDataSource(string connectionString);
    internal abstract string? ValidateConnectionString(string value);   // null = valid
    internal abstract string? UserName(string connectionString);        // for the MigrationsGrantTo check
    internal abstract void UseProvider(DbContextOptionsBuilder b, DbConnection connection);
    internal abstract void UseProvider(DbContextOptionsBuilder b, DbDataSource dataSource);
    internal abstract void UseProvider(DbContextOptionsBuilder b, string connectionString); // migrations

    // Model (called by AdminKitDbContext after the shared configuration).
    internal abstract AdminTableNames Tables { get; }       // schema and prefix (section 4.1)
    internal virtual void ConfigureConventions(ModelConfigurationBuilder b) { }
    internal abstract void ConfigureModel(ModelBuilder b);

    // Statements that LINQ cannot express (section 3).
    // Rows that match all filters (column = value, AND), locked to the end of the transaction.
    internal abstract IQueryable<T> ForUpdate<T>(DbContext c, params (string Column, object Value)[] filters) where T : class;
    internal abstract Task<ReservedAdmin?> ReserveAttemptAsync(DbContext c, AttemptReservation r, CancellationToken ct);
    internal abstract Task<DateTimeOffset> DatabaseNowAsync(DbContext c, CancellationToken ct);
    internal virtual Expression<Func<AdminAuditEntryRow, bool>> AfterCursor(DateTimeOffset at, long id, bool newer);
    internal abstract IQueryable<AdminAuditEntryRow> WhereIpIn(IQueryable<AdminAuditEntryRow> q, IPNetwork network);

    // Locks (section 3, L1 to L4).
    internal abstract Task<IAsyncDisposable> SessionLockAsync(DbConnection c, AdminLockKey key, bool wait, CancellationToken ct); // null-object when not taken
    internal abstract Task TransactionLockAsync(DbContext c, AdminLockKey key, CancellationToken ct);

    // Errors.
    internal abstract AdminDbError Classify(Exception exception);  // None, Unique, ForeignKey, InUse, Guard

    // Roles and rights.
    internal abstract string? ValidateRuntimeRole(string role);     // null = valid
    internal abstract Task CheckRuntimeRoleAsync(string migrationsConnectionString, string role, CancellationToken ct);
    internal abstract Task GrantRuntimeRightsAsync(string migrationsConnectionString, string role, CancellationToken ct);
    internal abstract Task<AdminAuditRights> ReadAuditRightsAsync(DbConnection runtime, CancellationToken ct);

    // Host entity contexts (section 3.4).
    internal virtual LambdaExpression? CaseInsensitiveLike => null; // null = EF.Functions.Like
}
```

How a provider plugs in:

1. Each provider package has one public static class with an extension method on
   `AdminKitOptions`: `UseNpgsql(string)`, `UseSqlServer(string)`, `UseSqlite(string)`. The names
   are the EF Core names. The method sets the internal `AdminKitOptions.ConnectionString` and the
   internal `AdminKitOptions.Dialect`. A second call with another provider throws
   `InvalidOperationException`.
2. `UseNpgsql` replaces the instance method of 0.4.0 with an extension method of the same name
   and signature in namespace `Microsoft.Extensions.DependencyInjection`, the namespace of
   `AddAdminKit`. A host that has no `using AdminKit;` (the getting-started sample, the packed
   test host) still finds it. A PostgreSQL host adds the package and changes no source line
   (section 7).
3. The options validator reports a missing dialect: "AdminKit has no database. Call
   o.UseNpgsql, o.UseSqlServer or o.UseSqlite (packages AdminKit.PostgreSql, AdminKit.SqlServer,
   AdminKit.Sqlite)."
4. `AdminKitDbContext` gets the dialect through a small internal `IDbContextOptionsExtension`
   that the dialect adds in `UseProvider`. `OnModelCreating` and `ConfigureConventions` call the
   dialect. A model cache key with the dialect type keeps the models apart in one process (the
   design host and the unit tests build more than one).

Why not the alternatives:

- A public abstract dialect makes the statement builders, the lock keys and the rights checks a
  public contract. A fourth provider can open an issue; we can make the seam public later.
- An interface with many members and no default bodies gives more code in each provider. The
  abstract class has default bodies (the keyset predicate, the search function).
- One package with the three dialects and a provider-name switch gives every host three drivers.

## 3. Inventory: every PostgreSQL-specific place and its equivalents

The PostgreSQL column is the code of 0.4.0. It moves to `AdminKit.PostgreSql` without a change of
behaviour.

**Raw SQL that LINQ can express becomes LINQ** (Q2). Today about 20 statements are
`ExecuteSqlAsync($"UPDATE admin.admins ...")` with the table name in the text. SQLite has no
schemas (section 4.1), SQL Server has no bare Boolean in `WHERE` (`AND is_active`), and the
names differ. `ExecuteUpdateAsync` and `ExecuteDeleteAsync` (EF Core 7 and later) give the same
single statement with the same `WHERE` condition on each provider, with the names from the model.
The `CASE` expressions of today become C# conditional expressions, which EF Core translates to
`CASE`. The 479 integration tests of today run unchanged on PostgreSQL and pin the behaviour.

### 3.1 Data access (`src/AdminKit`)

| # | Place | PostgreSQL (0.4.0) | SQL Server | SQLite |
|---|---|---|---|---|
| R1 | `Auth/AdminCredentialService.ReserveAsync` (attempt reservation) | One `UPDATE admin.admins SET access_failed_count = CASE ..., lockout_end = CASE ... WHERE id = @id AND (lockout_end IS NULL OR lockout_end <= @now) RETURNING ...` | The same `UPDATE` with `OUTPUT inserted.password_hash, ...` in place of `RETURNING` (no trigger on `admins`, so `OUTPUT` without `INTO` is allowed); `CASE WHEN inserted.lockout_end IS NOT NULL THEN 1 ELSE 0 END` for the Boolean | The same `UPDATE ... RETURNING` (SQLite 3.35 and later) |
| R2 | Other raw `UPDATE`s in `AdminCredentialService`, `AdminSignInService`, `AdminEnrollment` (TOTP step, recovery code use, lockout reset, pending sign-in, password hash, pending secret) | `ExecuteSqlAsync` with conditions in `WHERE` | LINQ `ExecuteUpdateAsync` with the same condition (all three) | as SQL Server |
| R3 | Row locks (`ForUpdate` with one or more `column = value` filters; the token lookups in `AdminLinkService` use two: `token_hash` and `purpose`): `AdminRoleAssignmentService` (SuperAdmin role row), `AdminRoleService` (role row), `AdminSuperAdminRole`, `AdminLinkService` (invitation and token by hash), `AdminProfileService` (admin row) | `FromSql("SELECT * FROM t WHERE c = @v FOR UPDATE")` | `SELECT * FROM t WITH (UPDLOCK, ROWLOCK) WHERE c = @v`. `UPDLOCK` keeps the lock to the end of the transaction and reads the last committed row also with `READ_COMMITTED_SNAPSHOT` (the Azure SQL Database default) | Plain `SELECT`. The unit of work starts each transaction with `BEGIN IMMEDIATE`, so it holds the database write lock already (section 4.4) |
| R4 | `Audit/AdminAuditReader` keyset cursor | `EF.Functions.LessThan(ValueTuple.Create(e.OccurredAt, e.Id), ...)` (Npgsql row value) | `occurred_at < @t OR (occurred_at = @t AND id < @id)` (default body of `AfterCursor`) | as SQL Server |
| R5 | `AdminAuditReader` IP filter | `inet` column; `EF.Functions.ContainedByOrEqual(e.Ip, cidr)` and the IPv4-mapped form | `varbinary(16)`. The converter writes every address as 16 bytes (IPv4 as `::ffff:a.b.c.d`) and reads a mapped address back as IPv4. A network is the byte range `[low, high]`; the filter is `ip BETWEEN @low AND @high` through a `DbFunction` with a translation that only the SQL Server and SQLite models register | `BLOB`, 16 bytes, the same converter and range (SQLite compares blobs with `memcmp`) |
| R6 | `Audit/AdminAuditRetentionService` cutoff | `SELECT now() - make_interval(days => @d)` | `SELECT DATEADD(day, -@d, SYSUTCDATETIME())` as `datetimeoffset` | The app clock (`TimeProvider`): SQLite runs in the host process, so the "database clock" is the same clock |
| R7 | Retention batch delete | `DELETE ... WHERE id IN (SELECT id ... ORDER BY id LIMIT 5000)` | LINQ `Where(occurred_at < cutoff).OrderBy(id).Take(5000).ExecuteDeleteAsync()` (all three) | as SQL Server |
| R8 | `Data/AdminKitXmlRepository` (Data Protection keys) | ADO.NET with positional `$1`, `$2` | Named parameters `@name`, `@xml` (all three drivers accept them); the table name from `AdminTableNames` | as SQL Server |
| R9 | `Data/AdminKitDataSource` | `NpgsqlDataSource.Create` | `SqlClientFactory.Instance.CreateDataSource` | `SqliteFactory.Instance.CreateDataSource` with `Foreign Keys=True` forced (the unit of work opens the connection itself, so EF Core does not turn the pragma on) |
| R10 | `Data/AdminDbContextFactory`, `AdminKitDbContextOptions`, `tools/AdminKit.DesignHost` | `UseNpgsql(connection or data source, ConfigureNpgsql)`; history table `admin.__migrations_history` | `UseSqlServer(...)`, `MigrationsHistoryTable("__migrations_history", "admin")`, `MigrationsAssembly("AdminKit.SqlServer")`. No `EnableRetryOnFailure`: the unit of work owns its transactions, as today | `UseSqlite(...)`, history table `admin_migrations_history` (no schema), `MigrationsAssembly("AdminKit.Sqlite")` |

### 3.2 Locks

| # | Place | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|---|
| L1 | `AdminKitMigrator`: one migration run at a time, session lock on its own connection, no timeout | `pg_advisory_lock(key)` / `pg_advisory_unlock` | `sp_getapplock @Resource = 'AdminKit.Migrate', @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = -1` / `sp_releaseapplock` | No own lock. EF Core 9 and later lock the migration run on SQLite (`__EFMigrationsLock` table); the test of two parallel runs checks it |
| L2 | `AdminKitMigrator` grant: transaction lock | `pg_advisory_xact_lock(key)` | `sp_getapplock ... @LockOwner = 'Transaction'` | Not used (no grant on SQLite) |
| L3 | `Authorization/AdminCodeRoleSync`: transaction lock | `pg_advisory_xact_lock(key)` | `sp_getapplock ... @LockOwner = 'Transaction'` | Nothing: the `BEGIN IMMEDIATE` transaction holds the write lock |
| L4 | `AdminAuditRetentionService`: one instance, try-lock | `pg_try_advisory_lock(key)` on a session | `sp_getapplock ... @LockOwner = 'Session', @LockTimeout = 0` (a result below 0 = skip) | No instance lock. Each batch is one write transaction; a second instance deletes other rows, and each entry counts only its own rows. Documented |

The lock keys of 0.4.0 stay the same numbers on PostgreSQL. SQL Server uses a resource name for
each key (`AdminKit.Migrate`, `AdminKit.Grant`, `AdminKit.CodeRoles`, `AdminKit.AuditRetention`).

### 3.3 Errors

| # | Place | PostgreSQL | SQL Server (`SqlException.Number`) | SQLite (`SqliteException.SqliteExtendedErrorCode`) |
|---|---|---|---|---|
| E1 | Unique: `AdminRoleService`, `AdminManagementService`, `AdminLinkService`, `Cli/AdminAccountCommands` | `23505` | 2627, 2601 | 2067 (`UNIQUE`), 1555 (`PRIMARYKEY`) |
| E2 | Foreign key on insert or update: `AdminRoleAssignmentService`, `AdminLinkService` | `23503` | 547 on `INSERT` / `UPDATE` | 787 (`FOREIGNKEY`) |
| E3 | Row in use on delete | `23503`, `23001` | 547 on `DELETE` | 787 |
| E4 | Audit guard: `AdminAuditRetentionService` | `42501` (trigger or missing right) | 50001 (the guard trigger `THROW`), 229 and 230 (permission denied), 547 from the retention `DELETE` (a row in the truncate guard table) | 1811 (`SQLITE_CONSTRAINT_TRIGGER`, from `RAISE(ABORT, ...)`) |

The core catches `DbUpdateException` and `DbException` and asks `dialect.Classify(ex)`. No
`PostgresException` stays in the core. SQL Server 547 also covers a `CHECK` constraint; the
classifier tells them apart by the operation (the callers know it, as today with `delete`).

### 3.4 Host entity contexts (`src/AdminKit/Entities`)

Entity CRUD runs on the host's `DbContext` (ADR-0011). Its provider is not always the AdminKit
provider.

| # | Place | Today | Change |
|---|---|---|---|
| H1 | `AdminEntityRuntime`, `AdminEntityReference`: search | `NpgsqlDbFunctionsExtensions.ILike` by reflection on the type | The search picks the function by the provider name of the host context. Npgsql: `ILike`, found at run time in the loaded provider assembly (the host context uses it, so it is loaded; no compile reference). `LikePattern` (`Entities/AdminEntityMember.cs`) also escapes `[` as `\[` (today only `\`, `%`, `_`): on SQL Server `[...]` is a character class; `\[` is a literal `[` on the three providers (with `ESCAPE '\'`, as today). A test searches for `a[b]%_c` on each provider. Every other provider: `EF.Functions.Like` (SQL Server: case-insensitive with the usual `_CI_` collation; SQLite: case-insensitive for ASCII only). Documented in `docs/entities.md` (Q4) |
| H2 | `AdminEntityRuntime.Writes`: duplicate, in use, missing reference | `PostgresException` codes | The classifier of the provider of the host context, from a static table of the three classifiers in the core that matches on the exception type name and reads the code through `DbException.SqlState` (Npgsql), or the `Number` / `SqliteExtendedErrorCode` property found by name. An unknown provider gives the general save error of today (Q4) |
| H3 | `AdminEntityRuntime`: JSON columns | store type `json` or `jsonb` | Also `json` on SQL Server 2025 and Azure SQL Database. No change in the code |

### 3.5 Model and migrations (`Data/AdminKitDbContext.cs`, `Data/Migrations`)

| # | Item | PostgreSQL (unchanged) | SQL Server | SQLite |
|---|---|---|---|---|
| M1 | Schema and names | schema `admin`, `snake_case` | schema `admin`, `snake_case` | no schema: prefix `admin_` on every table (`admin_admins`, `admin_roles`, `admin_audit_entries`, ...), so that a host table `roles` in the same file does not collide (Q6) |
| M2 | `settings.value`, audit `before` / `after` | `jsonb` | `nvarchar(max)` with `ISJSON(...) = 1` check | `TEXT` with `json_valid(...)` check |
| M3 | Time columns | `timestamptz` | `datetimeoffset(6)` (`HasPrecision(6)`: microseconds as on PostgreSQL, so an audit cursor round-trips) | `INTEGER`, UTC microseconds since the Unix epoch, through a value converter on every `DateTimeOffset` property **and** `DefaultTypeMapping<DateTimeOffset>` (so LINQ constants and parameters convert the same way). EF Core cannot compare or order `DateTimeOffset` as `TEXT` on SQLite (Q3) |
| M4 | IDs | `uuid` | `uniqueidentifier` | `TEXT` (EF Core default) |
| M5 | Byte columns with an index (`token_hash`, `code_hash`) | `bytea` | `varbinary(32)` (`varbinary(max)` cannot be in an index) | `BLOB` |
| M6 | Strings with an index (`normalized_email`, `normalized_name`, `settings.key`, `role_permissions.permission`) | `text` | `nvarchar(256)` for e-mail, `nvarchar(200)` for names and keys (see Q7); the services check the length before the write | `TEXT` |
| M7 | Collation of key strings (`settings.key`, `permission`, `kind`, `purpose`, audit `action`, `module`, `target_type`, `target_id`, `actor_id`, `outcome`, `correlation_id`) | default (case-sensitive) | `Latin1_General_100_BIN2`: case-sensitive and ordinal, as on PostgreSQL. Names and e-mail keep the database collation | `BINARY` (default) |
| M8 | `admin_invitations.role_ids` | `uuid[]` | JSON array in `nvarchar(max)` (EF Core primitive collection; no query reads into it) | JSON array in `TEXT` |
| M9 | Identity columns (`audit_entries.id`, `data_protection_keys.id`) | `GENERATED ALWAYS AS IDENTITY` (`UseIdentityAlwaysColumn`) | `IDENTITY(1,1)`. An explicit ID needs `SET IDENTITY_INSERT`, which needs `ALTER` on the table; the runtime user has no `ALTER` (same guarantee) | `INTEGER PRIMARY KEY AUTOINCREMENT`. Not a security boundary (section 5) |
| M10 | Check `ck_audit_entries_action` | `action ~ '^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*){1,3}$'` | No regular expressions in SQL Server 2019: `action NOT LIKE '%[^a-z0-9_.]%' COLLATE Latin1_General_100_BIN2 AND action LIKE '[a-z]%.[a-z]%'` and not `..`, `._`, a final `.`, more than three dots. The writer keeps the full rule (`ArgumentException`) | The same rule with `GLOB` |
| M11 | Other checks (`kind`, `purpose`, `actor_kind`, `outcome`, `id = 1`), filtered unique indexes (`accepted_at IS NULL AND revoked_at IS NULL`, `attempt_id IS NOT NULL`) | as today | the same text | the same text |
| M12 | Foreign keys | cascade and set null as today | the same. Each table has one foreign key to `admins`, so SQL Server has no multiple cascade paths | the same |
| M13 | Seed (`HasData` built-in roles) and the `Roles` migration SQL that gives each admin without a role the SuperAdmin role | in the 0.4.0 migrations | in `InitialCreate` (no admins exist yet, so the backfill is not needed) | as SQL Server |
| M14 | Audit guard | PL/pgSQL function and four triggers (section 5) | T-SQL triggers (section 5) | SQLite triggers (section 5) |
| M15 | `audit_entries.occurred_at` | trigger sets `now()` (transaction start) | default `SYSUTCDATETIME()`; an `AFTER INSERT` trigger refuses a row whose time is not within 5 seconds of the database time (no backdating) | the writer sets the app time |

### 3.6 Options, CLI and start

| # | Place | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|---|
| O1 | `AdminKitOptions.UseNpgsql` (public, instance) | becomes an extension method in `AdminKit.PostgreSql` (section 6) | `UseSqlServer` | `UseSqlite` |
| O2 | `Hosting/AdminKitOptionsValidator` | `NpgsqlConnectionStringBuilder` | `SqlConnectionStringBuilder`; the user of `MigrationsConnectionString` is `User ID` (none with integrated or Entra ID authentication: then the check reads `USER_NAME()` at migration time) | `SqliteConnectionStringBuilder`. `MigrationsConnectionString` is allowed (same file); `MigrationsGrantTo` is an options error ("SQLite has no database roles") |
| O3 | `Data/RoleName` | not empty, not `public`, not `pg_*` | not empty, not `public`, `dbo`, `guest`, `sys`, `INFORMATION_SCHEMA`, not `db_*` | `--grant-to` gives exit code 2 |
| O4 | `AdminKitMigrator.CheckGrantRoleAsync` | `pg_roles`, `pg_has_role`, owner checks | The user exists in `sys.database_principals`; it is not the migration user, `dbo` or the owner of schema `admin`. Then `EXECUTE AS USER = @u` and, as that user (effective rights, so also through roles and groups): `HAS_PERMS_BY_NAME('admin.audit_entries', 'OBJECT', p)` for `ALTER`, `CONTROL`, `TAKE OWNERSHIP`, `UPDATE`; `HAS_PERMS_BY_NAME('admin', 'SCHEMA', p)` for `ALTER`, `CONTROL`, `TAKE OWNERSHIP`; `HAS_PERMS_BY_NAME(owner, 'USER', 'IMPERSONATE')` for the owner of schema `admin`, the migration user and `dbo`; `HAS_PERMS_BY_NAME(NULL, 'DATABASE', p)` for `CONTROL`, `ALTER ANY SCHEMA`, `ALTER ANY ROLE`, `ALTER ANY USER`; `IS_ROLEMEMBER` for `db_owner`, `db_ddladmin`, `db_securityadmin`; then `REVERT`. Any of them = exit code 2 (it can disable the triggers or become the owner). One test for each path | not used |
| O5 | `GrantRuntimeRightsAsync` | `GRANT` on schema, tables, sequences; `REVOKE UPDATE, TRUNCATE, ...` on `audit_entries` | `GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::admin TO [u]` (also the tables of later migrations), `DENY UPDATE ON admin.audit_entries`, `DENY SELECT, INSERT, UPDATE, DELETE ON admin.__migrations_history`, `DENY INSERT, UPDATE, DELETE ON admin.audit_truncate_guard` (a guard row would make each retention `DELETE` fail with 547). The name is a parameter and the batch uses `QUOTENAME` | not used |
| O6 | `Audit/AdminAuditStartCheck` (runtime connection) | `has_table_privilege`, `pg_has_role`, `rolsuper` | `OBJECT_ID('admin.audit_entries')`; `HAS_PERMS_BY_NAME('admin.audit_entries', 'OBJECT', ...)` for `INSERT`, `UPDATE`; owner rights = the same list as O4 for the current user (object `ALTER`, `CONTROL`, `TAKE OWNERSHIP`; schema `ALTER`, `CONTROL`, `TAKE OWNERSHIP`; `IMPERSONATE` on the schema owner, the migration user when known, and `dbo`; database `CONTROL`, `ALTER ANY SCHEMA`; `db_owner`, `db_ddladmin`). The current user is the schema owner or `dbo` = owner rights. Same results as PostgreSQL: missing table or no `INSERT` stops the start; owner rights give the warning; `UPDATE` without owner rights gives the "grant again" warning. One test for each path | the table and the four guard triggers exist in `sqlite_master`, else the start stops. One information line at each start: "SQLite cannot protect the audit log from a process that can write the database file" |
| O7 | `Cli/AdminAccountCommands` | `PostgresException` 23505 | classifier (E1) | classifier (E1) |

## 4. Provider details

### 4.1 Table names

`AdminTableNames` holds the schema (or null) and the prefix (empty, or `admin_` on SQLite). The
model and the remaining raw SQL (R1, R3, R8, O5, O6) take the names from the EF model
(`GetTableName`, `GetSchema`, `ISqlGenerationHelper.DelimitIdentifier`), not from text.

### 4.2 SQL Server

- Versions: SQL Server 2019 and later, Azure SQL Database, Azure SQL Managed Instance.
  `OPENJSON` (primitive collections) needs compatibility level 130 or higher.
- `READ_COMMITTED_SNAPSHOT` can be on or off. R1, R2 and R3 give the same result in both modes:
  an `UPDATE` and an `UPDLOCK` read take update locks on the last committed row.
- EF Core writes inserts with `OUTPUT`. `audit_entries` has triggers, so its model declares them
  (`HasTrigger`), and EF Core uses `OUTPUT INTO` a table variable.
- `TRUNCATE` does not fire a trigger. It needs `ALTER` on the table, which the runtime user does
  not have. A second guard: a small table `audit_truncate_guard` with a foreign key to
  `audit_entries(id)` and no rows. A table that a foreign key references cannot be truncated, also
  by its owner (Q8). The runtime user gets `DENY INSERT, UPDATE, DELETE` on the guard table (O5),
  so it cannot add a row that blocks the retention `DELETE`. If a row is there all the same (the
  owner added it), the `DELETE` fails with 547; the retention classifier maps 547 on this table to
  `Guard` (E4), so the run stops with the guard entry.
- A guard error in a trigger is `THROW 50001`. In a trigger, `XACT_ABORT` is on, so the
  transaction of the unit rolls back, as on PostgreSQL.

### 4.3 PostgreSQL

No change of behaviour. The 0.4.0 migration classes and the snapshot move to
`src/AdminKit.PostgreSql/Migrations` with `git mv`. The migration IDs
(`20261204100703_InitialCreate` ... `20261204130916_Audit`) and the history table
(`admin.__migrations_history`) do not change, so EF Core finds them applied in an existing
database. Only the C# namespace changes; EF Core stores the ID, not the namespace.

Two tests pin this (section 9): the generated SQL script of all PostgreSQL migrations is equal
to the 0.4.0 script (kept as a test file), and the PostgreSQL model has no pending changes.

### 4.4 SQLite

- Locks: one write lock for each database file. `SqliteConnection.BeginTransaction()` starts
  with `BEGIN IMMEDIATE`, so each unit of work waits for the write lock at its start and then
  holds it. Row locks (R3) and the transaction locks (L3) are not needed. A unit that waits longer
  than `DefaultTimeout` (30 s) fails with `SQLITE_BUSY`. The plan spike checks the `BEGIN
  IMMEDIATE` behaviour of the unit of work with two parallel units.
- One host process, or several processes on a local file system. Not a network share. WAL mode
  is recommended; AdminKit does not change the journal mode of the host's file (Q9).
- Times: section 3.5 M3. All comparisons and orders of times (lockout, token expiry, invitation
  expiry, audit paging, retention) compare numbers.
- `RETURNING` needs SQLite 3.35; JSON functions need 3.38. The bundle of
  `Microsoft.EntityFrameworkCore.Sqlite` 10 is newer.
- No roles, no rights: `--grant-to` and `MigrationsGrantTo` are refused.

## 5. Audit log guarantees for each provider

| Guarantee | PostgreSQL (0.4.0) | SQL Server | SQLite |
|---|---|---|---|
| No `UPDATE` | trigger, all roles | `INSTEAD OF UPDATE` trigger with `THROW 50001`, all users; and `DENY UPDATE` for the runtime user | `BEFORE UPDATE` trigger with `RAISE(ABORT)` |
| No `DELETE` of an entry newer than 90 days | trigger | `AFTER DELETE` trigger: `THROW 50001` when a deleted row is newer than 90 days (database time) | `BEFORE DELETE` trigger with the app-written time |
| No `TRUNCATE` | statement trigger | no `ALTER` right for the runtime user; the foreign key guard table (4.2) | SQLite has no `TRUNCATE` (a `DELETE` without `WHERE` fires the row trigger) |
| No forged ID | trigger sets the ID | `IDENTITY`; `IDENTITY_INSERT` needs `ALTER` | none (not enforced) |
| No backdated time | trigger sets `now()` | default plus the 5-second `AFTER INSERT` check | none (not enforced) |
| Who can switch the guard off | owner, superuser | a user with `ALTER` on the table or schema, `db_owner`, `db_ddladmin`, `sysadmin`; the start check and the grant check report them | every process that can write the file |

SQLite still gets the triggers: they stop bugs and the UI, as the one-role PostgreSQL setup. The
docs say that SQLite gives no protection against code or people with access to the file.

## 6. Public API

Core `src/AdminKit/PublicAPI.Unshipped.txt`:

```text
*REMOVED*AdminKit.AdminKitOptions.UseNpgsql(string! connectionString) -> AdminKit.AdminKitOptions!
```

Package validation against 0.4.0 reports this removal (a binary break). A
`CompatibilitySuppressions.xml` in the core lists it. The baseline of `Directory.Build.props`
moves to 0.4.0, and its condition skips the three new packages (no earlier release).

New, each in `PublicAPI.Unshipped.txt` of its package, namespace
`Microsoft.Extensions.DependencyInjection` (the namespace of `AddAdminKit`, so a host needs no new
`using`):

```csharp
// AdminKit.PostgreSql
public static class AdminKitOptionsPostgreSqlExtensions
{   public static AdminKitOptions UseNpgsql(this AdminKitOptions options, string connectionString); }

// AdminKit.SqlServer
public static class AdminKitOptionsSqlServerExtensions
{   public static AdminKitOptions UseSqlServer(this AdminKitOptions options, string connectionString); }

// AdminKit.Sqlite
public static class AdminKitOptionsSqliteExtensions
{   public static AdminKitOptions UseSqlite(this AdminKitOptions options, string connectionString); }
```

No other public member changes. `MigrationsConnectionString`, `MigrationsGrantTo`,
`ApplyMigrationsOnStart`, `StoreDataProtectionKeysInAdminSchema` and `Audit.RetentionDays` keep
their names; their XML docs name the provider differences. `IAdminUnitOfWork` stays
provider-neutral (it exposes no connection type).

## 7. Breaking change and migration steps (0.4.x → 0.5.0)

`CHANGELOG.md` ("Changed", marked as breaking) and `README.md` give these steps.

PostgreSQL host:

1. Add the package `AdminKit.PostgreSql` with the same version as `AdminKit`.
2. Build. `o.UseNpgsql(connectionString)` compiles without a change (it is now an extension
   method of the new package, in namespace `Microsoft.Extensions.DependencyInjection`, as
   `AddAdminKit`).
3. Deploy. No migration runs: the migration IDs and the schema do not change. `admin-kit migrate`
   reports nothing to apply.

A library compiled against 0.4.0 that calls `UseNpgsql` must be compiled again (binary break).

New SQL Server or SQLite host: add `AdminKit.SqlServer` or `AdminKit.Sqlite`, call
`o.UseSqlServer(...)` or `o.UseSqlite(...)`, then run `admin-kit migrate` (SQL Server: with
`--grant-to <runtime-user>` for the two-user setup). There is no tool to move admin data from one
provider to another (out of scope).

## 8. Migration strategy for each provider

| | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| Where | `src/AdminKit.PostgreSql/Migrations` (the 0.4.0 set, moved) | `src/AdminKit.SqlServer/Migrations` | `src/AdminKit.Sqlite/Migrations` |
| First migration | the five 0.4.0 migrations | one new `InitialCreate` with the full 0.5.0 model, the seed and the guard SQL | the same, SQLite SQL |
| History table | `admin.__migrations_history` | `admin.__migrations_history` | `admin_migrations_history` |
| How EF Core finds them | `MigrationsAssembly` of the dialect. The classes keep `[DbContext(typeof(AdminKitDbContext))]`; the core gives `InternalsVisibleTo` to the provider assemblies | as PostgreSQL | as PostgreSQL |
| Applied by | `admin-kit migrate`, `ApplyMigrationsOnStart` (no change) | the same | the same |

Generation. `tools/AdminKit.DesignHost` stays the startup project. Its design-time factory reads
`--provider postgresql|sqlserver|sqlite` from the arguments after `--`:

```bash
dotnet ef migrations add <Name> --project src/AdminKit.SqlServer \
  --startup-project tools/AdminKit.DesignHost --output-dir Migrations -- --provider sqlserver
```

A new script `scripts/add-migration.sh <Name>` runs it for the three providers, makes the
classes `internal` and runs `dotnet format`. A model change gives three migrations with the same
name in one pull request. A unit test fails when one provider has pending model changes, or a
migration class is public (the tests of today, run for each provider assembly).

## 9. Tests

Tests first, as AGENTS.md says.

**Layout.**

```text
tests/AdminKit.Tests/                        unit and bUnit tests (no change); new dialect unit tests
tests/AdminKit.Database.Shared/              source files only, no csproj: provider-neutral database suites
tests/AdminKit.IntegrationTests/             PostgreSQL (today's project): all 479 tests stay, the moved
                                             suites are linked back in
tests/AdminKit.SqlServer.IntegrationTests/   Testcontainers MsSql: shared suites + SQL Server tests
tests/AdminKit.Sqlite.IntegrationTests/      temporary database file, no container: shared suites + SQLite tests
tests/AdminKit.PackageTests/                 packaged host, now for each provider
```

**Shared suites** (moved with `git mv` out of `AdminKit.IntegrationTests` and linked into the
three projects with `<Compile Include ... Link=...>`). A fixture interface `IAdminDatabase` gives
a new database, a runtime and a migration connection, a second user where the provider has users,
and capabilities (`HasRoles`, `ParallelWriteTransactions`). The suites:

- unit of work (commit, rollback, after-commit callbacks, nested units);
- attempt reservation under a parallel burst (no more verifies than the limit), TOTP replay,
  recovery code use once, pending sign-in;
- invitation accept and token use under parallel requests (R3), last SuperAdmin protection,
  role name unique, role in use;
- code role sync of parallel hosts (L3);
- audit writer and guard (update, delete of a new entry, truncate refused; old entry deleted);
  reader paging across equal times, IP and network filters (IPv4, IPv6, IPv4-mapped);
- retention batches, single instance (L4, skipped on SQLite by capability, with its own test),
  guard failure entry;
- migrations: from an empty database, two parallel runs (L1), no pending model changes;
  `--grant-to` accepted and refused cases (capability `HasRoles`), start check results;
- Data Protection key repository;
- CLI account commands (duplicate e-mail exit code 1);
- entity CRUD on a host context of the same provider: duplicate, in use, missing reference,
  search.

**PostgreSQL stays the same.** All tests of today run with the same assertions. New:
the golden migration script test and the model diff test (section 4.3); a test that the core
assembly has no reference to `Npgsql`.

**SQL Server only.** Container `mcr.microsoft.com/mssql/server:2019-latest`, one database for each
test class, `READ_COMMITTED_SNAPSHOT ON`; the lock suites also run once with it `OFF`. The image
can be changed with `ADMINKIT_TEST_MSSQL_IMAGE` (the 2019 image is `linux/amd64` only; on an arm64
computer use a 2022 image under emulation). Tests: the guard trigger codes, the truncate guard,
`DENY` for the runtime user, the 5-second time check, the role checks of O4 for each refused
right, `varbinary(16)` IP ranges, collation (`"Admin.Read"` and `"admin.read"` are two settings
keys), key length errors before the write.

**SQLite only.** A new file in a temporary folder for each test (not `:memory:`: the unit of work
and the parallel tests need several connections). Tests: two parallel units serialize and do not
fail inside the timeout; `SQLITE_BUSY` after the timeout is reported as an error; times before
1970 and after 9000 order correctly; `MigrationsGrantTo` and `--grant-to` are refused; the start
information line; the guard triggers stop a bug path.

**Dialect unit tests** (`AdminKit.Tests`, no database): option validation for each provider, the
version check, the role name rules, the IP converter and range, the cursor predicate, the
classifiers with real exception objects where the driver allows it (else in the integration
projects).

**UI and browser style tests.** No page changes, so the bUnit tests and the browser tests of
today (`ShellPageStyleTests`, `SignInPageStyleTests`, `BrowserCspTests`) stay on PostgreSQL. The
package test `The_packaged_pages_have_their_styles_and_the_host_brand_colour` becomes a theory
over the three providers: the packed host references `AdminKit` and one provider package from the
local feed, starts on that database, and checks the stylesheet, the input and button borders, and
no horizontal scroll at 360 px and 1280 px, as today. The packed host `Program.cs` keeps the text of 0.4.0 (no `using AdminKit;`, `o.UseNpgsql(...)`); it only gets the `AdminKit.PostgreSql` package reference. Its build is the test that a PostgreSQL host compiles with no source change (section 7). One more packed-host test signs in with a
SuperAdmin made by `admin-kit create-superadmin` on each provider (the end-to-end path through the
packages).

**Coverage.** The provider assemblies get coverage from their integration projects. The core
coverage stays as today.

## 10. Build, CI and release

- New projects in `AdminKit.slnx`: three source projects, two test projects.
- `Directory.Build.targets` (new): the exact project reference version target (section 1).
- `Directory.Build.props`: `PackageTags` without `postgresql` for the core; each provider adds
  its tag (`postgresql`, `sqlserver;azure-sql`, `sqlite`). Validation baseline 0.4.0; the three
  new packages have none.
- `ci.yml` `test` job: no change of the job name (it is a required check). It runs the SQL Server
  container through Testcontainers on `ubuntu-latest`. The first CI run measures the time; if the
  job becomes too slow, a later change splits it (Q10).
- `release.yml`: "Exactly 4 packages" becomes 7, with the names in the message.
- `.github/dependabot.yml`: `Microsoft.EntityFrameworkCore*` covers the two new EF Core
  providers; add `Microsoft.Data.SqlClient` and `Microsoft.Data.Sqlite*` to the major ignore list.
- `scripts/check.sh`: no new step (it runs all test projects). It prints the image variable when
  the SQL Server container does not start.
- `docker-compose.yml`: a SQL Server service in a profile (`docker compose --profile sqlserver up`)
  for the sample host.
- `samples/AdminKit.Sample`: a setting `Database:Provider` (default `postgresql`), so the sample
  runs on the three providers.

## 11. Documentation

- ADR-0012 (new, ACCEPTED after the plan review). ADR-0003 gets "Amended by
  ADR-0012" (PostgreSQL only); ADR-0008 lists the provider dependencies.
- `docs/architecture.md`: the package diagram; the data model with a column of store types for
  each provider; migrations; "Database roles" for PostgreSQL and SQL Server, and the SQLite text;
  "Audit and transactions" with the table of section 5; the lock list.
- `README.md`: packages, install lines for each provider, requirements (PostgreSQL 16+, SQL Server
  2019+ or Azure SQL Database, SQLite 3.38+), migration steps of section 7.
- `docs/getting-started.md`, `docs/modules.md`, `docs/identity.md`, `docs/store-billing.md`,
  `docs/entities.md`: the provider package in the setup lines; `entities.md` also gets the search
  and error differences (H1, H2).
- `CONTRIBUTING.md`: migrations for each provider and `scripts/add-migration.sh`; local SQL Server;
  `ADMINKIT_TEST_MSSQL_IMAGE`.
- `AGENTS.md`: "supports PostgreSQL only" becomes the three providers; the layout and CI lines.
- `CHANGELOG.md` `[Unreleased]`: Added (three packages), Changed (breaking, with the steps),
  the behaviour differences.

## 12. Behaviour differences (README and XML docs)

| Topic | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| Audit immutability | triggers; a separate runtime role cannot switch them off | triggers and `DENY`; a separate runtime user without `ALTER` cannot switch them off | triggers against bugs only; no protection from a process that can write the file |
| Parallel admins | row locks | row locks (`UPDLOCK`) | one writer at a time; others wait up to 30 s |
| Several servers | yes | yes | no (one machine, local file system) |
| Database roles, `--grant-to` | yes | yes (database users) | no |
| Entity search on a host context (H1) | case-insensitive (`ILIKE`) | depends on the column collation (usually case-insensitive) | case-insensitive for ASCII only |
| Key strings | case-sensitive | case-sensitive (binary collation); trailing spaces are not significant | case-sensitive |
| Table names | `admin.<table>` | `admin.<table>` | `admin_<table>` |

## 13. Files

- `src/AdminKit/`: `Data/AdminDbDialect.cs`, `Data/AdminTableNames.cs`, `Data/AdminDbError.cs`
  (new); changed: `AdminKit.csproj` (no Npgsql; `InternalsVisibleTo` for the providers),
  `Data/AdminKitDbContext.cs`, `AdminKitDbContextOptions.cs`, `AdminDbContextFactory.cs`,
  `AdminKitDataSource.cs`, `AdminKitMigrator.cs`, `AdminKitXmlRepository.cs`, `RoleName.cs`,
  `Auth/*` (R1, R2), `Accounts/*`, `Roles/*`, `Authorization/*` (R3, L3, E1 to E3),
  `Audit/AdminAuditReader.cs`, `AdminAuditRetentionService.cs`, `AdminAuditStartCheck.cs`,
  `Entities/AdminEntityRuntime*.cs`, `AdminEntityReference.cs`, `Hosting/AdminKitOptions*.cs`,
  `Cli/AdminAccountCommands.cs`, `PublicAPI.Unshipped.txt`, `CompatibilitySuppressions.xml`.
  `Data/Migrations/` moves out. No class grows: `AdminSignInService.cs` (489 lines) gets smaller
  when its raw SQL becomes LINQ.
- `src/AdminKit.PostgreSql/`, `src/AdminKit.SqlServer/`, `src/AdminKit.Sqlite/` (new): csproj,
  dialect, options extension, migrations, PublicAPI files.
- `tools/AdminKit.DesignHost/`, `tests/...` (section 9), `samples/AdminKit.Sample/`.
- `Directory.Build.props`, `Directory.Build.targets`, `AdminKit.slnx`, `.github/workflows/*.yml`,
  `.github/dependabot.yml`, `docker-compose.yml`, `scripts/add-migration.sh`.
- Docs of section 11.

## 14. Work order

One pull request (this one), in commits that each build and pass the tests:

1. Spike: `BEGIN IMMEDIATE` of the SQLite unit of work; `OUTPUT` and `HasTrigger` on the SQL
   Server audit table; `DefaultTypeMapping<DateTimeOffset>` for raw SQL parameters on SQLite.
   The results go into this plan before step 2.
2. Seam and PostgreSQL package: the dialect, `AdminKit.PostgreSql`, migrations moved, raw SQL to
   LINQ. Golden script test. All PostgreSQL tests green.
3. Shared test suites moved and linked.
4. SQL Server package, migrations, tests.
5. SQLite package, migrations, tests.
6. Packaged host theory, CI, release gate, docs, CHANGELOG.

## 15. Open questions (default in bold)

- Q1. Seam: **internal abstract class with `InternalsVisibleTo`, exact version** — or a public
  dialect that other people can implement.
- Q2. Raw SQL: **LINQ `ExecuteUpdate` / `ExecuteDelete` where it gives one statement with the
  same condition** (the PostgreSQL SQL text changes, the behaviour does not; 479 tests pin it) —
  or keep the 0.4.0 PostgreSQL text word for word and write three versions of each statement.
- Q3. SQLite times: **`INTEGER` UTC microseconds** (as the sibling EF Core store) — or ISO-8601
  UTC text with a fixed width (easy to read; also sorts correctly).
- Q4. Entity CRUD on a host context of another provider than the admin database: **the core
  knows the three providers by name for search and error codes, without a driver reference** — or
  only the provider of the registered AdminKit package (a host with an admin database on SQL
  Server and entities on PostgreSQL then gets case-sensitive search and the general save error).
- Q5. SQLite dependency: **`Microsoft.EntityFrameworkCore.Sqlite`** (with the native SQLite
  bundle; works without more setup) — or `Microsoft.EntityFrameworkCore.Sqlite.Core` (the host
  picks the native library, for example SQLCipher).
- Q6. SQLite table names: **prefix `admin_`** (`admin_admins`, `admin_admin_roles`) — or no prefix
  (a collision risk with host tables such as `roles` or `settings`).
- Q7. SQL Server lengths of indexed strings: **e-mail 256, names and keys 200** (the services
  check before the write) — or 450 for each (the EF Core default for an index key).
- Q8. SQL Server `TRUNCATE` guard: **also the empty foreign-key guard table** — or only the
  missing `ALTER` right (simpler; the owner can truncate).
- Q9. SQLite journal mode: **document WAL as recommended, do not set it** — or set WAL in the
  first migration (it changes the host's whole file).
- Q10. CI: **one `test` job** (the required check name stays) — or a matrix for each provider
  (faster, but the required check names change in the repository settings).
- Risk: the SQL Server 2019 image is large (about 1.5 GB) and `linux/amd64` only. CI has no
  problem; an arm64 developer sets `ADMINKIT_TEST_MSSQL_IMAGE`.
- Risk: the 5-second time check on SQL Server refuses an insert when the statement runs longer
  than 5 seconds between the default and the trigger. A single-row insert does not; a test pins
  the window.
- Risk: `EF.Functions.Like` on a host context with a case-sensitive collation gives a
  case-sensitive search. Documented (H1).

## 16. Plan deviations

The code differs from the plan in these points:

1. **Error classification and search are in the core, not in the dialect.** `AdminDbErrors`
   reads the three providers by exception type name and property name. The host entity context can
   use another provider than the AdminKit database (Q4), so one classifier for every context is
   simpler than a dialect member. For the same reason the search function (`ILIKE` or `LIKE`) is
   chosen in `AdminEntityExpressions.LikeMethod` from the provider of the host context.
2. **No `ReserveAttemptAsync` in the dialect.** The attempt reservation (R1) is also LINQ: one
   conditional `ExecuteUpdate` (the `SET` expressions read the old row), then a read of the row in
   the same transaction. The update locks the row to the commit, so the read sees the values of
   this attempt. The parallel-burst test passes on the three providers.
3. **New shared suites, not moved PostgreSQL tests.** `tests/AdminKit.Database.Shared` has new
   provider-neutral suites (migrations, unit of work and row locks, audit, errors and accounts,
   search), linked into the three projects. All PostgreSQL integration tests of 0.4.0 stay
   unchanged, which pins the PostgreSQL behaviour more strongly than a move.
4. **O4 does not refuse a user for `UPDATE` on the audit table.** The grant gives
   `DENY UPDATE`, and `DENY` wins over a grant through a role (for example `db_datawriter`). The
   start check (O6) still reports an `UPDATE` right as the "grant again" warning.
5. **The sample stays on PostgreSQL.** Its own data (Identity, its schemas, the health check) is
   PostgreSQL code of the sample, not of AdminKit. The packaged-host test starts a host from the
   packed packages on each provider instead, so `docker-compose.yml` has no SQL Server profile.
6. **No separate packed-host sign-in test.** The packed PostgreSQL host must keep the
   `Program.cs` of 0.4.0 (the compile test of review item 1), which has no command line. The style
   theory starts the packed host on each provider with `ApplyMigrationsOnStart` and loads the
   sign-in page and the shell, which covers the migrations and the data access of the packages.
7. **SQLite guard and time.** SQLite has two guard triggers (update, delete). The audit time is a
   column default from the database clock (`julianday('now')` as UTC microseconds), and the
   retention cutoff uses the same clock, not `TimeProvider`.
8. **Golden script.** The PostgreSQL script of 0.4.0 comes from a build of `main`; the test
   replaces the EF Core product version in the history rows before the comparison.
9. **Lengths (Q7).** The services already check the e-mail (254 characters) and the role name, so
   no new length check was needed for the SQL Server column lengths.
10. **Dependency patch.** The .NET security release of 2026-12-10 made restore fail on 10.0.15
    packages, also on `main`. This pull request moves the Microsoft.* packages to 10.0.16, adds the
    `Microsoft.AspNetCore.App` framework reference to the test projects (it prunes the vulnerable
    transitive `Microsoft.Extensions.Validation`) and pins `Microsoft.Bcl.Cryptography` 10.0.16 in
    the test host.
11. **Package tests.** The packed test packages get the version `99.0.0-packagetest.<time>`:
    package validation puts the released 0.4.0 baseline into the same NuGet cache, and the host
    must get the packages of this build.

