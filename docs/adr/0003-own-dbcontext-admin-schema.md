# 0003. Own DbContext, migrations and schema `admin` in PostgreSQL

- Status: ACCEPTED (amended by [ADR-0012](0012-database-provider-packages.md): PostgreSQL, SQL Server and SQLite)
- Date: 2026-12-04

## Context

The admin stores admins, roles, audit entries, settings and module data. The host already has a
database and its own migrations.

## Options

1. **Add AdminKit entities to the host's DbContext.** The host's migrations then change when
   AdminKit changes, and AdminKit cannot ship tested migrations.
2. **Separate database.** One more resource to run and back up; no transaction with host data.
3. **Own DbContext and migrations in a separate schema of the host's database.**

Database support: PostgreSQL only, or every EF Core provider.

## Decision

Option 3, PostgreSQL only.

- `AdminKitDbContext` maps to schema `admin`. Its migrations history table is
  `admin.__migrations_history`.
- A package that stores data has its own DbContext and migrations in the same schema, with a
  table prefix and its own history table `admin.__migrations_history_<module>`.
- All AdminKit contexts in a scope share one connection and one transaction
  (`IAdminUnitOfWork`), so a change and its audit entry commit together.
- The host applies migrations with a startup option or with `admin-kit migrate` from its own
  executable. A separate migration role (owner of the schema) and runtime role (data rights
  only) are recommended; `migrate --grant-to <role>` grants the runtime rights.

## Consequences

- AdminKit ships tested migrations. Host and admin migrations do not conflict.
- One database, one backup. The host must not write to schema `admin`.
- PostgreSQL only: we use `jsonb`, `timestamptz`, triggers (append-only audit) and test against
  one real database. Other databases are a non-goal.
- AdminKit pins the major version of EF Core and Npgsql. A host must use the same major version.
- Migrations are forward-only. A shipped migration never changes.
- With one database role for migrations and runtime, the audit triggers protect against bugs and
  the UI only, not against code that can drop a trigger.

## Amendment (2026-12-10, #86)

[ADR-0012](0012-database-provider-packages.md) replaces "PostgreSQL only". The own context, the
schema `admin` (on SQLite the table prefix `admin_`), the own history table, the shared unit of
work and the two-user setup stay. Each provider package ships its own migrations; the
PostgreSQL migrations of 0.4.0 move to `AdminKit.PostgreSql` without a change. On SQLite the
audit triggers protect against bugs only.

