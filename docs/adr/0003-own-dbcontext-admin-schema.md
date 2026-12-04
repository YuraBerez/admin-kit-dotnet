# ADR-0003: Own DbContext, migrations and schema `admin` in PostgreSQL

Status: ACCEPTED
Date: 2026-12-04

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

Option 3, PostgreSQL only. `AdminKitDbContext` maps to schema `admin` and has its own migrations
history table there. A package that stores data (for example `AdminKit.StoreBilling`) has its own
DbContext, migrations and history table in the same schema, with a table prefix. The host applies
migrations with a startup option or with the `admin-kit migrate` command of its own executable.

## Consequences

- AdminKit ships tested migrations. Host and admin migrations do not conflict.
- One connection string, one backup. The host must not write to schema `admin`.
- PostgreSQL only: we use `jsonb`, `timestamptz`, triggers (append-only audit) and test against
  one real database. Other databases are a non-goal.
- AdminKit pins the major version of EF Core and Npgsql. A host must use the same major version.
- Migrations are forward-only. A shipped migration never changes.
