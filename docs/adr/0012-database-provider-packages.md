# 0012. Database provider packages with an internal dialect

- Status: ACCEPTED
- Date: 2026-12-10

## Context

AdminKit works only with PostgreSQL (ADR-0003). `AdminKit` references the Npgsql EF Core provider,
ships PostgreSQL migrations, and uses PostgreSQL features: `FOR UPDATE` row locks,
`PostgresException` codes, `jsonb`, `inet` for the audit IP filter, advisory locks, PL/pgSQL
audit triggers, and a role check that proves that the runtime role cannot change the audit log.
Hosts on SQL Server, Azure SQL Database or SQLite cannot use AdminKit (#86).

## Options

1. One package with all dialects and a switch on the provider name. Each host gets three drivers.
2. A provider-neutral core and one package for each database. The dialect is an internal abstract
   class of the core, and the provider packages are friend assemblies.
3. As option 2, with a public dialect that other people can implement.

## Decision

Option 2.

- `AdminKit` is the core. It has the `AdminKitDbContext` with the provider-neutral model, the
  internal `AdminDbDialect`, and all services and pages. It references
  `Microsoft.EntityFrameworkCore.Relational` and no database driver.
- `AdminKit.PostgreSql`, `AdminKit.SqlServer` and `AdminKit.Sqlite` each contain one dialect, its
  migrations and one options method: `UseNpgsql`, `UseSqlServer`, `UseSqlite`. Each references
  its EF Core provider (AdminKit makes its own context and connection) and the core with an exact
  version. The dialect also checks the core version at start.
- PostgreSQL keeps the behaviour, the schema and the migration IDs of 0.4.0. An existing database
  needs no migration. `UseNpgsql` becomes an extension method with the same signature in namespace
  `Microsoft.Extensions.DependencyInjection` (as `AddAdminKit`), so a host adds one package and
  changes no source line.
- SQL Server 2019 and later, and Azure SQL Database: `UPDLOCK, ROWLOCK` row locks, `sp_getapplock`,
  `SqlException` numbers, the IP as `varbinary(16)` with a byte range filter, T-SQL guard
  triggers, `DENY` for the runtime user, and a start check from the database permissions.
- SQLite: the database write lock (`BEGIN IMMEDIATE`) in place of row and advisory locks, times as
  `INTEGER` microseconds, the IP as a 16-byte `BLOB`, table prefix `admin_`. The guard triggers
  stop bugs only; SQLite cannot make the audit log immutable. The docs say so.
- Raw SQL that LINQ can express becomes `ExecuteUpdate` / `ExecuteDelete`, also the attempt
  reservation (one conditional `UPDATE`, then a read of the locked row in the same transaction).
  Raw SQL remains only for row locks, the database clock, locks, the IP range filter and the
  rights checks, with the table names from the model.
- The break goes into 0.5.0, with migration steps in the CHANGELOG and the README.

Details: [plan](../plans/database-providers.md).

## Consequences

- A PostgreSQL host adds one package. Its schema does not change.
- Each model change needs three migrations, one for each provider. A test fails when one is
  missing.
- The integration tests run on three databases. The SQL Server container makes CI slower. The
  SQLite tests need no container.
- The audit guarantees differ for each provider (plan section 5). SQLite is for small or local
  hosts.
- A fourth database needs a change in this repository. If a request comes from outside, a public
  dialect (option 3) can come later.

## Links

- Amends [ADR-0003](0003-own-dbcontext-admin-schema.md) (PostgreSQL only) and
  [ADR-0008](0008-dependency-policy.md) (provider dependencies).
- Plan: [database-providers](../plans/database-providers.md)
