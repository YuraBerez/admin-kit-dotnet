# Implementation plan: audit log (#6)

- Issue: #6 (Audit log)
- Status: round 2, after plan review (CHANGES: 4 🟠, 1 🟡, no 🔴). All findings are fixed in
  this text; no further review round. Q1 to Q11 are decisions (section 13).
- Fixed decisions: ADR-0001 to ADR-0010, `docs/architecture.md` (sections "Database roles",
  "Audit and transactions", "Admin context", threats T10 and T11), the core plan
  ([core-shell.md](core-shell.md)), the auth plan ([admin-auth.md](admin-auth.md)) and the
  permissions plan ([permissions.md](permissions.md)). This plan builds on `AdminKitDbContext`
  (schema `admin`), `IAdminUnitOfWork` (one connection and one transaction), `IAdminContext`,
  `AdminActor`, the grant SQL of `AdminKitMigrator`, the permission registry and the internal
  audit hooks of #4 and #5. Where this plan adds a detail that the documents do not give, it says
  so.

## 1. Scope

| In #6 | Not in #6 (owner) |
|---|---|
| Table `audit_entries`, migration `Audit`, the guard triggers and the runtime role rights | The action runner, row and bulk actions (#7). The runner calls the #6 API |
| `IAdminAuditLog` (public, `AdminKit.Abstractions`): write in the current unit of work, and the "attempted + result" helper for a call outside the transaction | The public event bus and the event types (#7) |
| Redaction of `before` and `after` (attribute and name rules) | Users module actions and their entries (#8). #8 calls `IAdminAuditLog` |
| The implementations of the internal hooks `IAdminAuthAuditHook` (#4) and `IAdminRoleAuditHook` (#5) | New audit actions of #4 and #5. Those features name their actions; #6 stores them |
| Retention option, minimum 90 days, retention job | Export (CSV, SIEM stream) and a log shipper (later; Q8) |
| Audit page with filters and keyset paging; permission `audit.read`; menu item | Audit of read access (Q6) |
| A start check of the runtime role rights on `audit_entries` | Partitioning (section 9) |

Order: #6 starts after #4 PR 1 and #5 PR 1 (both merged). PR 1 of #6 replaces the no-op
`IAdminAuthAuditHook`, so every auth and CLI entry that #4 writes (also the entries of #4 PR 2,
PR #32) goes to the table without a change in #4. The role hook does not exist in `main` yet: it
comes with #5 PR 3. The PR (#5 PR 3 or #6 PR 2) that merges second wires the role hook to the
writer (the same rule as permissions Q7).

## 2. Data model

### Table `admin.audit_entries`

| Column | Type | Rule |
|---|---|---|
| `id` | `bigint`, `GENERATED ALWAYS AS IDENTITY`, PK | Order of the log; the paging key |
| `occurred_at` | `timestamptz`, not null | Set by the database (`now()`, the transaction start), see "Time" |
| `actor_kind` | `text`, not null, check `admin`, `system`, `anonymous` | New column (not in the architecture table): the page filters by kind and shows a badge |
| `actor_id` | `text`, not null, at most 200 | Admin ID (GUID text), `system:<job>` or `anonymous`. No foreign key: an entry stays after the admin is deleted (auth plan A5) |
| `actor_name` | `text`, not null, at most 200 | Copy of the display name at write time |
| `ip` | `inet`, null | `IAdminContext.RemoteIp`; null for the CLI and jobs |
| `action` | `text`, not null, at most 100 | Rule `^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*){1,3}$` (check constraint and a C# check). Examples: `auth.sign_in`, `admins.invite.create`, `auth.recovery_code.used` |
| `module` | `text`, not null, at most 50 | The first segment of `action`, set by the writer. Kept as a column for the filter index |
| `target_type` | `text`, not null, at most 100 | `admin`, `role`, `token`, `invitation`, `audit`, a user type key of #8 |
| `target_id` | `text`, null, at most 200 | The ID of the target; null for an entry about a set (retention) |
| `outcome` | `text`, not null, check `succeeded`, `failed`, `attempted` | |
| `attempt_id` | `bigint`, null | New column: in a result entry, the `id` of its `attempted` entry. No foreign key (retention deletes by age, and the attempt is the older row) |
| `before` | `jsonb`, null | Redacted state before the change (section 3) |
| `after` | `jsonb`, null | Redacted state after the change |
| `reason` | `text`, null, at most 1,000 | The reason that the admin typed, or a short code (`password`, `replay`, `source=cli`). Longer text is cut with `…` |
| `correlation_id` | `text`, not null, at most 100 | `IAdminContext.CorrelationId` (trace ID of the request or circuit) |

Why `attempt_id`: `IAdminContext.CorrelationId` is per scope. In a Blazor circuit, many actions
have the same value, so "the `attempted` entry without a result" cannot be found by the
correlation ID. The correlation ID stays for the link to logs and traces.

### Time

`occurred_at` comes from the database clock. A `BEFORE INSERT` trigger sets
`NEW.occurred_at := now()`, so a writer cannot put a false time into an entry (a backdated entry
would also pass the delete rule at once). The change and its entry get the same time (one
transaction). Tests that need old rows insert them as the database superuser with triggers off
(section 10). See Q5.

### Actor

| Kind | `actor_id` | `actor_name` | From |
|---|---|---|---|
| `admin` | admin ID | display name of the admin | `IAdminContext.Actor` (cookie claims) |
| `system` | `system:cli`, `system:setup`, `system:role-sync`, `system:audit-retention` | same as ID | `AdminActor.System(job)` |
| `anonymous` | `anonymous` | `anonymous` | sign-in steps before the session exists; the target is the admin |

The writer stores the actor that it gets. It does not look up names. #6 PR 1 fixes the merged
#4 call sites that differ from the auth plan (decision Q9), before the hook writes rows, while a
rename costs nothing:

| Call site (`main`) | Now | Fix in #6 PR 1 |
|---|---|---|
| `AdminSignInService.cs:106` | `auth.sign_in` `succeeded` with `AdminActor.Anonymous` | Actor = the admin (ID and display name of the admin that signed in) |
| `AdminSignInService.cs:247` | `auth.sign_out` with the admin ID as the display name | Actor = `IAdminContext.Actor` (display name from the session claims) |
| `AdminEnrollment.cs:138` | `auth.mfa.enrolled` | `admins.mfa.enroll` `succeeded`, actor = the admin |
| `AdminEnrollment.cs:180` | `auth.mfa.enroll` (`failed`) | `admins.mfa.enroll` `failed` (reason as now) |

Tests: the integration tests read the four rows and check the action, the actor kind, the actor
ID and the actor name.

### Outcome

- `succeeded`, `failed`: the result of a change in the transaction, or of a host store call.
- `attempted`: written and committed before a call outside the transaction (section 4).
- The page shows a fourth state, **unknown**: an `attempted` entry without a result entry
  (`attempt_id` = its `id`) that is older than 5 minutes. Younger: **pending**. This state is
  computed in the query; no row is updated.

## 3. Redaction

`before` and `after` are `object?` in the API. The writer serializes them with `System.Text.Json`
to a `JsonNode`, applies the rules, and stores the result. A secret never reaches the database,
the log or the page.

Rules (T10):

1. **Attribute.** A property or field with `[AdminAuditRedact]` (public, `AdminKit.Abstractions`)
   is written as `"***"`. A contract modifier on the `JsonSerializerOptions` of the writer does
   this, so the getter is not called.
2. **Name.** A property name or a dictionary key is normalized (lower case; `_`, `-` and spaces
   removed). It is redacted when it contains one of: `password`, `passwd`, `passphrase`, `jwt`,
   `secret`, `token`,
   `apikey`, `privatekey`, `hash`, `salt`, `otp`, `recovery`, `credential`, `connectionstring`,
   `authorization`, `cookie`, `nonce`. The list is an internal constant with a unit test. False
   positives are accepted (more is redacted, never less).
3. **Bytes.** A `byte[]`, `ReadOnlyMemory<byte>` or `Memory<byte>` value is written as
   `"[bytes]"` (it can be a key).
4. **Shape limits.** Depth at most 8 (deeper nodes become `"[depth]"`), cycles are ignored, enums
   are written as strings. A serialized `before` or `after` larger than 16 KB (UTF-8) is replaced
   by `{"_truncated": true, "bytes": <n>}`.
5. **Not scanned:** string values, `reason`, `target_id`. A secret in a value with a neutral name
   is not found. Callers pass no secrets; the module guide (#10) says so. The stores of #8 and of
   StoreBilling return no secrets (architecture).
6. A serialization error (for example a getter that throws) does not stop the action: the field
   is written as `{"_error": "<exception type name>"}` and a warning is logged. The exception
   message is not stored (it can hold data).

The role hook passes `AdminRoleSnapshot` objects (name, description, kind, sorted permissions):
no secret. The auth hook passes no `before` or `after`.

## 4. Write API

### Public (`AdminKit.Abstractions`)

The name `IAdminAuditLog` comes from the architecture (module API sketch). It is not renamed.

```csharp
namespace AdminKit;

/// Writes audit entries. Actor, IP and correlation ID come from IAdminContext; the time comes
/// from the database.
public interface IAdminAuditLog
{
    /// Adds the entry to the current IAdminUnitOfWork. It commits or rolls back with the change.
    /// Throws InvalidOperationException when no unit is active, and ArgumentException for a bad
    /// action name or a value that is too long.
    Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default);

    /// For a call outside the AdminKit transaction (a host store, StoreBilling). Commits an
    /// "attempted" entry in its own unit, runs the call, then commits a "succeeded" or "failed"
    /// entry with attempt_id = the attempted entry. A failed call: the "failed" entry has the
    /// exception type name in reason, and the exception is thrown again. A canceled call
    /// (OperationCanceledException) gets no result entry: the outcome is unknown.
    /// Throws InvalidOperationException when a unit is active (the attempted entry must commit
    /// before the call).
    Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> call,
        CancellationToken cancellationToken = default);
}

public sealed record AdminAuditEntry(string Action, string TargetType, string? TargetId,
    object? Before = null, object? After = null, string? Reason = null)
{
    /// Succeeded by default. WriteAroundAsync ignores it.
    public AdminAuditOutcome Outcome { get; init; } = AdminAuditOutcome.Succeeded;
}

public enum AdminAuditOutcome { Succeeded = 0, Failed = 1, Attempted = 2 }

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class AdminAuditRedactAttribute : Attribute;
```

- `WriteAsync` rejects `Outcome = Attempted` with `ArgumentException`. Only `WriteAroundAsync`
  writes an `attempted` entry, because only it writes the result entry. An `attempted` entry from
  `WriteAsync` would show as unknown forever (review 🟡).
- `WriteAsync` outside a unit throws (Q11). An entry that commits without its change, or a change
  without its entry, is the failure that the design exists to stop.
- A failed insert (for example a constraint error) throws, so the unit rolls back the change too.
  An admin write that cannot be audited does not happen.
- `WriteAroundAsync`: if the result entry cannot be written (database down), the error is logged
  and the result of the call is returned. The page then shows the attempt as unknown. The host
  store call is not repeated.
- The #7 action runner uses `WriteAroundAsync` for host store actions and `WriteAsync` for
  changes in schema `admin`. #8 and third-party modules use the same two methods (Q7).

### Internal (`AdminKit`)

- `AdminAuditWriter` (scoped): `WriteAsync(AdminActor actor, AdminAuditEntry entry, ...)`.
  It validates, redacts, and inserts with a context from `AdminDbContextFactory` (the context
  joins the active unit). It returns the new `id` (`RETURNING id`), which `WriteAroundAsync`
  needs.
- `AdminAuditLog : IAdminAuditLog` takes the actor, IP and correlation ID from `IAdminContext`
  and calls the writer.
- The hook adapters (section 6) call the writer with the actor of the hook entry, because a sign-in
  step or a CLI command has an actor that is not the context actor.

## 5. Migration, triggers and database roles

### Migration `Audit`

The table comes from the EF model (`AdminAuditEntryRow` in `AdminKitDbContext`, snake case by the
existing convention, generated class `internal`). `migrationBuilder.Sql` adds the function and
the triggers; `Down` drops them before the table.

```sql
CREATE FUNCTION admin.audit_entries_guard() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    NEW.occurred_at := now();
    RETURN NEW;
  ELSIF TG_OP = 'UPDATE' THEN
    RAISE EXCEPTION 'admin.audit_entries is append-only: UPDATE is not allowed'
      USING ERRCODE = '42501';
  ELSIF TG_OP = 'DELETE' THEN
    IF OLD.occurred_at > now() - interval '90 days' THEN
      RAISE EXCEPTION 'admin.audit_entries: an entry newer than 90 days cannot be deleted'
        USING ERRCODE = '42501';
    END IF;
    RETURN OLD;
  ELSE -- TRUNCATE
    RAISE EXCEPTION 'admin.audit_entries is append-only: TRUNCATE is not allowed'
      USING ERRCODE = '42501';
  END IF;
END $$;

CREATE TRIGGER audit_entries_insert BEFORE INSERT ON admin.audit_entries
  FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
CREATE TRIGGER audit_entries_update BEFORE UPDATE ON admin.audit_entries
  FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
CREATE TRIGGER audit_entries_delete BEFORE DELETE ON admin.audit_entries
  FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
CREATE TRIGGER audit_entries_truncate BEFORE TRUNCATE ON admin.audit_entries
  FOR EACH STATEMENT EXECUTE FUNCTION admin.audit_entries_guard();
```

- The 90 days are a constant in the function, not a setting (architecture). Only a new migration
  can change it.
- The triggers apply to every role, also the owner. Only the owner (the migration role) or a
  superuser can disable or drop them. That is the documented limit of T11.
- `ERRCODE 42501` (`insufficient_privilege`) lets the tests and the writer tell a guard error
  from other errors.

### Runtime role rights

`GrantSql` in `AdminKitMigrator` grants `SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA
admin`. Each grant run gives `UPDATE` on `audit_entries` again, so the `DO` block adds after the
table grant:

```sql
EXECUTE format('REVOKE UPDATE, TRUNCATE, REFERENCES, TRIGGER ON admin.audit_entries FROM %I', role_name);
```

Result for the runtime role: `SELECT`, `INSERT`, `DELETE` on `audit_entries`, and the existing
`USAGE, SELECT` on the identity sequence. It cannot update (privilege and trigger), truncate
(privilege and trigger), delete a row newer than 90 days (trigger), or disable a trigger (not the
owner).

### Retention: how the runtime role deletes

The question "how does the runtime role delete if the triggers block DELETE" has this answer: the
triggers do not block every `DELETE`. They block a `DELETE` of a row newer than 90 days. The
runtime role has `DELETE`, so the retention job runs with the normal runtime connection and needs
no third role, no `SECURITY DEFINER` function and no trigger bypass.

- What the trigger guarantees: no role without owner rights can remove an entry younger than 90
  days.
- What it does not guarantee: that the configured retention (for example 365 days) is kept. Code
  with the runtime role can delete entries between 90 and 365 days. This is the same trust level
  as the rest of the runtime role (T14). Alternative considered: a `SECURITY DEFINER` function
  owned by the migration role, and no `DELETE` for the runtime role. It does not help, because
  the function must take the retention from the runtime caller (the setting lives in the host
  options). Not chosen.
- One role for both (no `--grant-to`): the triggers stop bugs and the UI, not code with the role.
  This is in the architecture already.

### Grant: reject a role with owner rights

The table owner, a member of the owner role and a superuser can disable the triggers
(`ALTER TABLE ... DISABLE TRIGGER`, `SET session_replication_role`). A runtime role with such
rights makes the guard empty. `GrantRoleSql` (`AdminKitMigrator.cs:58`) checks only the exact
role. #6 adds to that check, for the role given to `--grant-to` and `MigrationsGrantTo`:

- `pg_has_role(@role, <owner of schema admin>, 'USAGE')` or
  `pg_has_role(@role, <owner of admin.__migrations_history>, 'USAGE')` is true (the role is a
  member of the migration or owner role), or
- `rolsuper` of the role is true.

Result: `GrantRoleRejectedException` with "the role '<r>' is a superuser or a member of the
owner role of schema admin; it can disable the audit triggers. Use a runtime role without these
rights." Exit code 2 in the CLI; an options error at start for `MigrationsGrantTo`.

### Start check of the rights

An upgrade that runs `migrate` without `--grant-to` (and without `MigrationsGrantTo`) leaves the
runtime role with no rights on the new table. Sign-in writes `auth.sign_in` in the same unit as
the sign-in (`AdminSignInService.cs:96-109`), so then no admin can sign in. A start step (in
`AdminKitStartupService`, after migrations) runs one query on the runtime connection:

```sql
SELECT to_regclass('admin.audit_entries') IS NOT NULL                   AS table_exists,
       has_table_privilege('admin.audit_entries', 'INSERT')              AS can_insert,
       has_table_privilege('admin.audit_entries', 'UPDATE')              AS can_update,
       pg_has_role(current_user, c.relowner, 'USAGE')                   AS owner_rights,
       (SELECT rolsuper FROM pg_roles WHERE rolname = current_user)     AS is_superuser
FROM pg_class c WHERE c.oid = to_regclass('admin.audit_entries');
```

(The real query checks `table_exists` first, because `has_table_privilege` fails on a missing
table.)

- Table missing (migrations pending, `ApplyMigrationsOnStart` off): **the start fails** with
  "AdminKit audit table is missing; run `admin-kit migrate`".
- No `INSERT`: **the start fails** with "AdminKit cannot write audit entries; run
  `admin-kit migrate --grant-to <runtime-role>`". Fail closed: a host that cannot audit does not
  serve the admin.
- `owner_rights` or `is_superuser` true (one-role setup, or a runtime role with owner rights):
  log warning "the AdminKit database role can disable the audit triggers; use a separate runtime
  role (see Database roles)". The start continues: the one-role setup is allowed (architecture).
- `UPDATE` without owner rights: log warning "the runtime role can update audit entries (the
  trigger still blocks it); run the grant again".

## 6. Wiring into the existing hooks

| Hook (owner) | Where it is called | Implementation in #6 |
|---|---|---|
| `IAdminAuthAuditHook` (#4, in `main`) | `AdminCredentialService` (sign-in, MFA, recovery code, lockout), `AdminAccountCommands` (CLI), and in PR #32 `AdminSignInService` and `AdminEnrollment` | `AdminAuthAuditHook` maps `AdminAuthAuditEntry` to the writer: actor = `entry.Actor`, outcome string to enum, `TargetType`, `TargetId`, `Reason`; IP and correlation ID from `IAdminContext` (null IP for the CLI). Replaces `NoOpAdminAuthAuditHook` in `AddAdminKit` |
| `IAdminRoleAuditHook` (#5 PR 3, not in `main`) | Role service, assignment service, code-role sync | `AdminRoleAuditHook`: `before` and `after` = the `AdminRoleSnapshot` objects (assignment: the role name lists), target `role` / `RoleId` (assignment: `admin` / `AdminId`) |
| None (new in #6) | Retention job | Writes `audit.retention` itself |

Actions that reach the table through these hooks (the list of the auth and permissions plans;
the hooks pass them through, #6 adds no names except `audit.retention`):

| Source | Actions | Actor |
|---|---|---|
| Sign-in (#4) | `auth.sign_in` (`failed`: `password`, `locked_out`, `inactive`), `auth.mfa` (`failed`: `totp`, `replay`, `recovery_code`), `auth.recovery_code.used`, `auth.locked_out`, `auth.sign_out`, `auth.step_up` | admin or anonymous |
| MFA enrollment (#4) | `admins.mfa.enroll` (`succeeded`, `failed`); renamed from `auth.mfa.enrolled` and `auth.mfa.enroll` in #6 PR 1 (Q9) | admin |
| Lockout (#4) | `auth.locked_out` (in the same unit as the failure that locks) | anonymous |
| Admin accounts (#4) | `admins.create` (source `cli`, `setup`, `invite`), `admins.invite.create` / `.revoke` / `.accept`, `admins.deactivate` / `.reactivate` / `.delete` / `.unlock`, `admins.password.change` / `.reset_link` / `.reset`, `admins.mfa.enroll` / `.reset` / `.recovery_codes`, `admins.sign_out_everywhere` | admin, `system:cli`, `system:setup`, anonymous (accept) |
| Setup (#4) | `setup.token.create`, `setup.complete` | `system:cli`, `system:setup` |
| CLI (#4, in `main`) | `admins.create` (`source=cli`), `setup.token.create`, `admins.unlock`, `admins.mfa.reset`, `admins.password.reset` | `system:cli` |
| Roles (#5 PR 3) | `roles.create`, `roles.update`, `roles.delete`, `roles.convert`, `admins.roles.assign` | admin |
| Code-role sync (#5 PR 2 and 3) | `roles.sync` (insert, change, mark removed) | `system:role-sync` |
| Retention (#6) | `audit.retention` | `system:audit-retention` |

Security events survive a rollback of the caller. `AdminCredentialService` refuses to run inside
an open unit (`AdminCredentialService.cs:326`) and commits its own units: a failed sign-in, a
failed MFA step and the lockout entry commit in a unit that no caller can roll back. Test: a
failed sign-in that is called from code that then throws still leaves its `auth.sign_in`
`failed` row; a call inside an open unit throws and writes nothing.

Not audited (logged only, as the auth and permissions plans say): a failed sign-in for an
unknown email, a rate-limited request, `TotpSecretUnreadable`, a denied permission check (Q3).

Test change: `AccountCommandTests.Account_commands_write_their_audit_entries` keeps its
recording hook; a new integration test checks the rows in `audit_entries` for the same commands.

## 7. Retention job

Option (in `AdminKitOptions`):

```csharp
public sealed class AdminAuditOptions
{
    public const int MinimumRetentionDays = 90;
    /// Null (default): keep every entry. Else at least 90 and at most 3,650.
    public int? RetentionDays { get; set; }
}
// AdminKitOptions.Audit { get; }
```

- The options validator rejects a value below 90 or above 3,650 (`OptionsValidationException` at
  start, as the other options).
- `AdminAuditRetentionService` (`BackgroundService`) runs only when `RetentionDays` is set. First
  run 5 minutes after start, then every 24 hours (timer on `TimeProvider`, so tests use a fake).
- Each run: `pg_try_advisory_lock(<constant key>)` on a separate session; no lock means another
  instance runs it, so this one skips. Then batches, each in its own unit of work:

  ```sql
  DELETE FROM admin.audit_entries
  WHERE id IN (SELECT id FROM admin.audit_entries
               WHERE occurred_at < now() - make_interval(days => @days)
               ORDER BY id LIMIT 5000);
  ```

  until a batch deletes fewer than 5,000 rows. Short transactions, no long lock.
- Each batch that deletes at least one row writes its `audit.retention` entry **in the same
  unit** as the delete: `succeeded`, target `audit`, no target ID, `after = {"deleted": n,
  "cutoff": "<timestamptz>", "olderThanDays": d}`, actor `system:audit-retention`. A crash between
  batches cannot leave a deletion without its entry (review 🟠). A batch that deletes nothing
  writes no entry (no daily noise). The new entry is younger than the cutoff, so a later batch
  does not delete it.
- A guard error (`42501`) in a batch means a clock or configuration problem: log error, stop the
  run, write `audit.retention` `failed` with reason `guard`.
- The job does not run in a CLI process (`admin-kit ...`); the CLI host does not start hosted
  services of the web host. A CLI command for retention is Q10.

## 8. Audit page

- Route `/audit` in the `AdminKit` assembly, `[AdminPermission("audit.read")]`, menu item "Audit
  log" (internal menu registry, filtered by permission). Module ID `audit`.
- Permission in `AdminKitPermissions`: `audit.read`, module `audit`, granted to the built-in role
  Admin (SuperAdmin has every permission), not to Manager, `Sensitive: true` (IP addresses and
  personal data in `before` and `after`). See Q4.
- Read-only. No delete, edit or export control. Reads use a context with `AsNoTracking`, outside a
  unit (no transaction needed).

Filters (all optional, combined with `AND`, kept in the query string so a link can open a
filtered view, for example from the admin detail page: `/audit?targetType=admin&targetId=<id>`):

| Filter | Match |
|---|---|
| From, to | `occurred_at` range. Shown and entered in UTC, with the label "UTC" (no time zone setting in 0.1) |
| Actor | Actor kind; and an admin picked from an autocomplete over `admins` (exact `actor_id`). A deleted admin: type the ID |
| Module, action | Exact module (list of the modules found in the registry plus `auth`, `setup`, `audit`); exact action |
| Target | `target_type` exact, `target_id` exact |
| Outcome | `succeeded`, `failed`, `attempted`, unknown (section 2) |
| Correlation ID | Exact |
| IP | Exact address or a network (`ip <<= @cidr`) |

- No free-text search (no `ILIKE` on a large table).
- Paging: keyset on `id` (`WHERE id < @cursor ORDER BY id DESC LIMIT @size`), 50 rows per page
  (25, 50, 100 to choose), "Newer" and "Older" buttons. No total count (`count(*)` on a large
  table is slow).
- Columns: time, actor (name and a kind badge), action, target, outcome (badge; unknown and
  pending computed by a `NOT EXISTS` on `attempt_id`), IP. A row opens a detail panel: reason,
  correlation ID, `before` and `after` as indented JSON with the changed top-level keys marked,
  the attempt and its result linked to each other.
- Rendering: text only, Razor encoding, no `MarkupString` (T5: names and values come from app
  users). Redacted values show as `***`, as stored. The page shows only what the writer stored,
  and the writer stored no secrets.
- All text in `AdminKitStrings.resx`.
- Reading the audit page is not audited (Q6).

## 9. Performance

- Write cost: one insert per audited action, in the same transaction. Admin traffic is low. Failed
  sign-ins of known admins are bounded by the lockout (auth plan R12).
- Indexes (B-tree):
  - PK `id`: default order and paging.
  - `(occurred_at, id)`: time range filter with the keyset paging key, and the retention scan.
  - `(actor_id, id)`, `(target_type, target_id, id)`, `(module, action, id)`: the main filters,
    each with the paging key.
  - `(correlation_id)`.
  - `(attempt_id) WHERE attempt_id IS NOT NULL`: the unknown-outcome check.
- Every page query is `ORDER BY id DESC LIMIT n` with a keyset bound, so one index range scan.
- Retention: batches of 5,000; the delete trigger runs per row, which is acceptable at this
  size.
- **Partitioning is not in 0.1.** When a host has tens of millions of rows, monthly range
  partitions on `occurred_at` would let retention drop a partition. That needs a new guard
  design (an event trigger for `DROP`, a partition owner story). A later issue, if a host needs
  it.

## 10. Tests

### Unit (`tests/AdminKit.Tests`)

- Redaction: attribute on a property and a field; each name in the list (plain, `snake_case`,
  `kebab-case`, mixed case, nested object, dictionary key, array of objects); `byte[]`; depth
  limit; cycle; size cap; a getter that throws gives `_error` with the type name only.
- Action rule: valid (`auth.sign_in`, `admins.invite.create`, `auth.recovery_code.used`) and not
  valid (one segment, five segments, upper case, `.` at the end, longer than 100).
- Entry limits: `reason` cut at 1,000; `target_id` longer than 200 rejected.
- `WriteAsync` with `Outcome = Attempted` throws `ArgumentException`.
- Hook adapters: outcome string mapping, actor pass-through, module from action.
- Options validator: `RetentionDays` 89 and 3,651 rejected, 90 and null accepted.
- Unknown and pending state from `attempted` entries (with a `TimeProvider` fake).

### Integration (`tests/AdminKit.IntegrationTests`, Testcontainers PostgreSQL)

Tamper attempts. The `PostgresFixture` creates a runtime role; the database is migrated with
`--grant-to` that role, and the tests connect as that role:

- `UPDATE admin.audit_entries ...` fails (`42501`).
- `DELETE` of a row of today fails (`42501`, trigger).
- `DELETE` of a row with `occurred_at` 91 days ago works. The old row is inserted by the
  superuser with `SET session_replication_role = replica` (triggers off for that session).
- `TRUNCATE admin.audit_entries` fails.
- `ALTER TABLE admin.audit_entries DISABLE TRIGGER ALL` and `DROP TRIGGER` fail (not the owner).
- `INSERT` with an explicit `occurred_at` of last year stores `now()`.
- `has_table_privilege(<runtime>, 'admin.audit_entries', 'UPDATE')` is false after the grant runs
  twice (a second grant does not give `UPDATE` back).
- `migrate --grant-to` a role that is a member of the migration role: exit code 2, no grant. The
  same for a superuser role. `MigrationsGrantTo` with such a role: options error at start.
- As the owner (one-role setup): `UPDATE`, a new-row `DELETE` and `TRUNCATE` also fail
  (trigger).

Transactions:

- Change plus `WriteAsync` in one unit, the work throws after the write: no entry and no change.
- An invalid entry (constraint error) inside a unit: the change rolls back too.
- `WriteAsync` with no unit throws `InvalidOperationException`; `WriteAroundAsync` inside a unit
  throws.
- `WriteAroundAsync`: success gives `attempted` plus `succeeded` with `attempt_id`; a throwing
  call gives `failed` and the exception reaches the caller; a canceled call gives only
  `attempted`; a result write that fails (connection broken by the test) leaves only
  `attempted`, and the page query reports it as unknown.

Retention (fake `TimeProvider` for the timer; old rows inserted by the superuser as above):

- Rows 100, 200 and 400 days old, `RetentionDays = 180`: only the 200 and 400 rows go; one
  `audit.retention` entry with `deleted = 2`.
- `RetentionDays = 90`: a row of 89 days stays.
- More than one batch (12,000 old rows): all go, one entry per batch (3), and the sum of
  `deleted` is 12,000.
- A batch whose entry insert fails (forced by the test): the batch rolls back, no row of it is
  deleted.
- Nothing to delete: no entry.
- Two hosts run the job at once: one deletes, the other skips (advisory lock).

Wiring:

- CLI commands (`create-superadmin`, `create-setup-token`, `unlock`, `reset-mfa`,
  `reset-password`): one row each, actor `system:cli`, null IP, in the same transaction (a
  command that fails after the change writes no row).
- Sign-in failure for a known admin, lockout: rows with the client IP.
- Role changes and `roles.sync`: in the PR that wires the role hook.
- Secrets: the auth plan test with the capturing logger is extended. After the happy path and the
  failure cases, the text of every `before`, `after` and `reason` in `audit_entries` holds no
  password, code, token, nonce or secret.
- Start check: a runtime role without `INSERT` fails the start with the grant message; a missing
  table (migrations pending, no start migration) fails the start; the one-role setup and a
  runtime role that is a member of the owner role start with the warning line.
- Security events survive a caller rollback (section 6): the failed sign-in row stays after the
  caller throws; a call inside an open unit throws and writes nothing.
- The four fixed #4 call sites (section 2): action, actor kind, actor ID and actor name.

Page:

- Deny matrix: `/audit` without `audit.read` is denied; with it and without MFA is denied
  (sensitive).
- bUnit: the filters write the query string and read it back; keyset buttons; unknown and pending
  badges; `before` and `after` render as text (a value with `<script>` shows as text); `***`
  shows.

Migrations: no pending model changes; `Up` then `Down` removes the function and the triggers.

## 11. Public API

Every member gets XML docs and a `PublicAPI.Unshipped.txt` line.

- `AdminKit.Abstractions`: `IAdminAuditLog` (`WriteAsync`, `WriteAroundAsync<T>`),
  `AdminAuditEntry` (record, `Outcome` init property), `AdminAuditOutcome`,
  `AdminAuditRedactAttribute`.
- `AdminKit`: `AdminAuditOptions` (`MinimumRetentionDays`, `RetentionDays`),
  `AdminKitOptions.Audit`. `IAdminAuditLog` is registered as scoped by `AddAdminKit`.
- Public names that are data, not types: the permission `audit.read`, the action
  `audit.retention`, the actor `system:audit-retention`.
- Internal: the writer, the hook adapters, the retention service, the entity row, the page.

`docs/architecture.md` changes in the PRs: the two new columns (`actor_kind`, `attempt_id`), the
database time, the `REVOKE` after the grant, the `IAdminAuditLog` second method, the redaction
rules, the retention option and job, the start check.

## 12. Risks

- **R1: one database role.** With no separate runtime role, code with the role can disable the
  triggers. Documented (T11); the guide (#10) recommends two roles.
- **R2: upgrade without a new grant.** The runtime role has no rights on the new table, and every
  audited write fails. Mitigation: the start check (section 5), the `MigrationsGrantTo` warning
  that exists, a `CHANGELOG.md` upgrade note.
- **R3: redaction gaps.** A secret in a value under a neutral name is stored. Mitigation: the
  attribute, the name list, the rule that stores return no secrets, the secrets test; the module
  guide says to pass explicit snapshots, not entities.
- **R4: audit volume.** Failed sign-ins of known admins add rows; the lockout bounds them. The
  retention job and the indexes keep the table usable. No partitioning in 0.1.
- **R5: correlation ID per scope, not per action.** Pairing by `attempt_id` avoids the problem
  for the outcome; the page filter by correlation ID can show several actions of one circuit.
  Accepted.
- **R6: personal data.** IP addresses, names and `before`/`after` of app users stay for the
  retention period, also after an admin or a user is deleted (append-only). The host sets the
  retention to fit its policy; the guide (#10) says so. No erasure path in 0.1.
- **R7: database time and app time differ.** The page shows the database time. Tests cannot use a
  `TimeProvider` fake for `occurred_at`; they insert old rows with triggers off.
- **R8: a module calls a host store inside a unit with `WriteAsync`.** The store call is then
  outside the transaction but the entry says `succeeded` before the commit. Mitigation:
  `WriteAroundAsync`, the module guide; #7's action runner does it right by default.
- **R9: the order with #5 PR 3.** The role hook is a seam with a no-op default; whichever PR
  merges second wires it.
- **R10: caller-set IDs break the order.** The page and the retention rely on `id` order. `id`
  is `GENERATED ALWAYS AS IDENTITY`; the entity maps it as database-generated only, and no code
  path sets it (`OVERRIDING SYSTEM VALUE` is never used). A test checks that the insert has no
  `id` value.
- **R11: the redaction list ages.** New secret names appear (`passphrase` and `jwt` are in the
  list now). The list is an internal constant with a unit test; a new name is a patch release.
- **R12: time range plus paging.** A time filter with keyset paging needs `(occurred_at, id)`,
  not `(occurred_at)` alone; the index in section 9 has both columns. The query plan test in PR 3
  checks an index scan for a time range page.

## 13. Decisions (maintainer answers in the plan review)

The review agreed with the recommendations of Q1 to Q8, Q10 and Q11. Q9 changed: #32 merged
before the review, so #6 PR 1 fixes it.

| # | Question | Decision |
|---|---|---|
| Q1 | Default retention | Null (keep everything). The host opts in to deletion; the minimum is 90 days |
| Q2 | Retention in options or on a settings page | Options only in 0.1. A page setting would let a compromised SuperAdmin session shorten the retention; the trigger floor stays, but the options keep it in deployment control |
| Q3 | Audit denied permission checks (`AdminForbiddenException`) | No in 0.1: log only (warning, as the permissions plan does). An attacker or a careless page controls the volume |
| Q4 | `audit.read` defaults | Granted to Admin, not Manager; `Sensitive: true` |
| Q5 | Time source of `occurred_at` | Database `now()` with the insert trigger (section 2). Not the app `TimeProvider` |
| Q6 | Audit the reading of the audit page | No in 0.1 |
| Q7 | Who owns the "attempted + result" helper: #6 or #7 | #6 (`WriteAroundAsync`), so #7 and #8 and third-party modules use one implementation |
| Q8 | Export (CSV) or a stream to an external log store | Not in 0.1; a later issue. An external copy is the real answer to T11 with one role |
| Q9 | Action names and actors that differ between the auth plan and PR #32 (`auth.mfa.enroll` / `auth.mfa.enrolled` against `admins.mfa.enroll`; `auth.sign_in` `succeeded` with the anonymous actor; `auth.sign_out` with the ID as the name) | #6 PR 1 fixes the merged call sites `AdminSignInService.cs:106` and `:247` (actor and display name) and `AdminEnrollment.cs:138` and `:180` (names to `admins.mfa.enroll`), with tests (section 2). Before the hook writes rows, so the rename costs nothing |
| Q10 | A CLI command for retention (`admin-kit prune-audit`) for hosts that do not run the hosted service | Not in 0.1. Add it when a host asks |
| Q11 | `WriteAsync` with no active unit: throw, or open its own unit | Throw. A silent own unit would commit the entry without the change |

## 14. PR split

1. **PR 1: table and write path.** Migration `Audit` (table, indexes, function, triggers),
   `REVOKE` in the grant, the start check, `IAdminAuditLog.WriteAsync`, `AdminAuditEntry`,
   `AdminAuditOutcome`, `AdminAuditRedactAttribute`, writer and redaction, `AdminAuthAuditHook`
   (auth and CLI entries go to the table), the grant check for owner members and superusers,
   the four #4 call-site fixes (Q9), `Attempted` rejected by `WriteAsync`. Tests: tamper set,
   grant rejection, start check, transactions, rollback survival of security events, redaction,
   CLI and sign-in rows, secrets test, migrations.
2. **PR 2: external calls, retention, roles.** `WriteAroundAsync`, `AdminAuditOptions`, the
   validator, the retention service; `AdminRoleAuditHook` if #5 PR 3 merged (else #5 PR 3 wires
   it). Tests: `WriteAroundAsync` cases, retention cases, role rows.
3. **PR 3: page.** `audit.read`, the menu item, the page with filters, keyset paging and the
   detail panel, deny matrix entry, bUnit tests. Closes #6.

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry (PR 1 with the upgrade
note on the grant), `PublicAPI.Unshipped.txt` lines, `docs/architecture.md` updated for the
details in section 11.

## Spike (before PR 1, results in this file)

| # | Question | Fallback |
|---|---|---|
| S1 | EF Core insert with `occurred_at` set by the `BEFORE INSERT` trigger: `HasDefaultValueSql("now()")` plus `ValueGeneratedOnAdd` reads the value back with `RETURNING`, and the model has no pending change | Raw `INSERT ... RETURNING id, occurred_at` on the unit connection |
| S2 | The runtime role (not the owner) gets `42501` on `ALTER TABLE ... DISABLE TRIGGER`, and a member of the owner role does not (so the grant check must reject members); `REVOKE UPDATE` after `GRANT ... ON ALL TABLES` holds on the second grant run | Grant per table, `audit_entries` left out of the loop |
| S3 | `session_replication_role = replica` in the Testcontainers superuser session lets the tests insert old rows | `ALTER TABLE ... DISABLE TRIGGER audit_entries_insert` as the owner in the test, enabled again after |

Results (PostgreSQL 18, before PR 1; the PR 1 tests repeat them on the real migration):

- **S1: works, no fallback.** `UseIdentityAlwaysColumn` plus `HasDefaultValueSql("now()")` with
  `ValueGeneratedOnAdd`: the insert sends no `id` and no `occurred_at`, and EF Core reads both
  back with `RETURNING` (the value equals the transaction `now()`). The model has no pending
  change.
- **S2: works, one change to section 5.** The runtime role gets `42501` on `DISABLE TRIGGER`,
  `DROP TRIGGER`, `SET ROLE <owner>` and `SET session_replication_role`. A member of the owner
  role (default `INHERIT`) disables the triggers. A member granted `WITH INHERIT FALSE` has
  `pg_has_role(..., 'USAGE') = false` but can `SET ROLE` to the owner and then disable the
  triggers, so the grant check and the start check use `pg_has_role(..., 'MEMBER')`, not
  `'USAGE'`. `REVOKE UPDATE, TRUNCATE` after `GRANT ... ON ALL TABLES` holds after a second grant
  run. Also: `to_regclass` fails with "permission denied for schema" for a role without `USAGE`
  on schema `admin`, so the start check reads `pg_class` and checks `has_schema_privilege`.
- **S3: works.** The superuser with `session_replication_role = replica` inserts a row of 91
  days; the runtime role then deletes it.

## Revision log

- PR 3: paging is a keyset on (`occurred_at`, `id`) with a row value comparison, not on `id`
  alone, so a time range page uses the index `(occurred_at, id)` (R12) and the order is the
  displayed time; the `id` breaks ties inside one transaction. The detail is a panel opened by
  `?entry=<id>` (a link, so it also works in a new tab). The actor filter is a kind list plus an
  exact actor ID text field; the admin autocomplete waits for the admin pages of #4. The module
  filter is an exact text field, not a list. An outcome filter of `pending` is not offered.

- PR 2: `WriteAroundAsync` gets a second overload with a result mapper
  (`Func<T, AdminAuditResult>`: outcome, `after` and reason from the returned value, taken after
  the call), from the #7 plan review (🔴: a returned failure was recorded as `succeeded`). A
  canceled call now gets a `failed` result entry (reason = exception type name) instead of no
  result entry; a missing result now means only "the result write failed or the process
  stopped". The overload without a mapper takes a required `CancellationToken` (RS0026/RS0027:
  only the overload with the most parameters has optional ones). A mapper that throws or returns
  null after the call returned writes no result entry and does not throw (review of PR 2: the
  side effect is done, so `failed` would be false and a retry could repeat it); the attempt shows
  as unknown. Retention pauses 200 ms between batches.

- Round 2 (plan review CHANGES, 4 🟠, 1 🟡): the grant rejects a member of the owner role and a
  superuser, and the start check warns on them; the start fails when the table is missing or the
  runtime role cannot insert; the retention entry is written in each batch's unit; #6 PR 1 fixes
  the merged #4 call sites (Q9); `WriteAsync` rejects `Attempted`. Also: security events survive
  a caller rollback (stated and tested); `passphrase` and `jwt` in the redaction list; index
  `(occurred_at, id)`; risks R10 to R12; Q1 to Q11 recorded as decisions.
