# 0011. Entity CRUD over the host DbContext with an optional write handler

- Status: ACCEPTED
- Date: 2026-12-06

## Context

Issue #14 lets a host list, filter, create, edit, delete and export its own EF Core entities in
the admin. The entities live in the host's `DbContext` and schema, not in schema `admin`. Some
hosts write through their own commands and unit of work (Clean Architecture), so a direct
`SaveChanges` from the admin would skip their rules. Plan: [plans/entity-crud.md](../plans/entity-crud.md).

## Options

1. **A new package `AdminKit.EntityFrameworkCore`** with the grid, the form and the EF code.
   It adds no dependency isolation: `AdminKit` already references EF Core and MudBlazor
   (ADR-0003, ADR-0008). It adds one more package for the host to align.
2. **In `AdminKit`, reads and writes always through the host `DbContext`.** Simple, but a host
   with its own command rules cannot use it for writes.
3. **In `AdminKit`, reads through the host `DbContext`; writes through the `DbContext` by default
   or through an optional host handler `IAdminEntityHandler<TEntity>`.** The contracts without
   EF types go to `AdminKit.Abstractions`.

Audit: (a) one transaction with the host write, or (b) an `attempted` entry, the write, and a
result entry (`IAdminAuditLog.WriteAroundAsync`), as for user stores.

## Decision

Option 3 with audit (b).

- `AdminKitBuilder.AddEntity<TContext, TEntity>(key, configure)` registers an entity in the
  built-in module `entities`. Permissions are `entities.<key>.read|create|update|delete|export`;
  routes are under `/entities/<key>`.
- The registered fields are an allowlist. AdminKit never reads or writes another member.
- `TContext` is resolved in a new DI scope per operation. AdminKit never ignores the host's query
  filters, except a soft-delete filter that the host names.
- Every write, delete and action target is found through the base scope (`e.Query`, not
  soft-deleted) first; a missing row is `not_found` and no handler is called.
- With a handler, AdminKit validates, checks the permission and audits, and the handler writes.
- Sensitivity belongs to the member: masked in list and detail, never exported, searched,
  filtered, sorted or audited by value (start check).
- The audit stores changed field names by default, values only for fields with `.AuditValues()`,
  and the ID and title only for a delete.
- AdminKit adds no table, no migration and no package dependency. A spatial type maps through a
  computed field in host code; AdminKit references no spatial library.

## Consequences

- Hosts with and without their own command rules can use the same registration.
- The permission names and the action IDs (`entities.<key>.*`) are public API and are stored in
  roles and in the audit log; a rename is a breaking change.
- The audit is not in the host transaction: a stop between the write and the result entry shows
  as "unknown outcome" on the audit page, and a parallel write can show in the before/after diff
  of a handler write.
- The host data stays in the host schema. The host must keep the EF Core major version of
  AdminKit (ADR-0003).
- Module-scoped entities (permissions `<module>.<key>.*`) can come later as a new builder member
  without a break.
