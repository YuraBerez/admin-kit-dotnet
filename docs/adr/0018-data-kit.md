# 0018. Data kit: server-paged table, pager and display parts

- Status: PROPOSED
- Date: 2026-12-13

## Context

Each list page builds its own table, search box and pager (`UserList`, `AuditLog`, `EntityList`,
the files and billing pages). The pages differ in paging (offset with a total, or keyset cursors
without a total), in date text and in how they show IDs. Raw IDs and UTC strings reach the admin.
A list can hold many rows and a query can be slow, so a table that loads every row is not allowed.

## Options

1. **Data source.**
   a. The table takes an `IReadOnlyList<T>` and pages in memory.
   b. The table takes one callback with page, sort, search and a cancellation token.
2. **Paging model.**
   a. Offset only.
   b. Offset and opaque cursors in the same request and result type.
3. **Actor names.**
   a. Each page resolves its own names.
   b. One port, `IAdminActorResolver`, with a batch call that takes the caller's permissions; only admin-account names are cached.
4. **Date zone.**
   a. The browser zone, read with a script.
   b. The existing dashboard zone option.

## Decision

1b: only one page is in memory, and the host keeps its own query. 2b: the audit log needs cursors
and must not lose them. 3b: one query for each page; user names show only to a caller who may read that user type (else the short ID) and are never cached across callers; admin-account names are cached 60 s and evicted on rename or deactivation. 4b: no new script
and no CSP change; the zone can be revisited later (open question in the plan).
The table cancels a stale request, drops its result (last request wins) and does nothing after dispose. Forward-only lists use opaque cursors with a stack in the table; request and page types are init-only records. Card mode keeps table semantics (explicit roles, visually hidden header) and does not duplicate the DOM. Components follow ADR-0015: no MudBlazor
type in a public member, text from resx, `aria-*` built in, card mode by CSS only.

Number: 0017 belongs to the dashboard layout ADR (`feat/dashboard-admin-layout`, PR #118), so this ADR is 0018.

## Consequences

- A host list becomes one callback and a list of column definitions; #62 to #65 can replace the
  existing tables one by one.
- The request and page types, the column API and `IAdminActorResolver` are public: after the first
  release they are hard to change (ADR-0009).
- A page with unknown total cannot show "page 3 of 12"; it shows the row count only.
- Dates show in one zone for all admins until a per-admin zone exists.

See [ui-kit.md](../ui-kit.md) for the usage after the code lands.
