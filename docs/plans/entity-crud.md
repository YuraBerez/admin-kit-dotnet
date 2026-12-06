# Implementation plan: entity CRUD from code registration (#14)

- Issue: #14 (Entity CRUD from code registration), milestone v0.4.
- Status: approved (plan review round 2). PR 1 (reads), PR 2 (form, validation, EF writes,
  soft delete, audit), PR 3 (write handler, reference picker, lat/lng input) and PR 4 (actions,
  deleted rows and restore, CSV export) are implemented; see section 13 for the other PRs. Open
  questions Q1 to Q10 (section 14) use their default.
- Fixed decisions: ADR-0003 (PostgreSQL only, EF Core major pinned), ADR-0005 (permissions),
  ADR-0006 (module API, actions on entities and an action runner come with #14), ADR-0008
  (dependencies), ADR-0010 (public `.razor` pages). New decision: ADR-0011 (draft, PROPOSED).
- Builds on merged code: `AdminKitBuilder`, the built-in module set, `AdminModuleCatalog`,
  `AdminPageScanner` and `AdminRouteView`, `AdminActionRunner` and `AdminActionBar`,
  `IAdminAuditLog.WriteAroundAsync` with a result mapper, `AdminAuditRedactor`, the users module
  (the pattern for keyed registration, page access per key, list state and store calls), and the
  new shell design (`AdminPage` with `Subtitle`, flat cards and tables, theme; PR #77).

## 1. Scope

| In #14 | Section |
|---|---|
| Register a host entity in code: `AddEntity<TContext, TEntity>(key, e => ...)` | 3 |
| Columns, filters, search, sort, server-side paging over the host `DbContext` | 5 |
| Detail page; form fields; create, update, delete | 6 |
| Validation: EF model metadata, DataAnnotations, field rules, a custom validator | 6 |
| Optional write hook `IAdminEntityHandler<TEntity>` for hosts with their own command rules | 7 |
| Permissions per entity and operation: read, create, update, delete, export | 4 |
| Audit of every write: changed field names by default, values only per field on opt-in; sensitive members masked everywhere | 8 |
| Row and bulk actions on entities (action runner with a second target type) | 9 |
| CSV export: streamed, CSV-injection safe, audited | 10 |
| Field kinds: text, number, Boolean, enum, date/time, Guid, JSON, reference, computed pair (lat/lng) | 5.2 |
| Soft delete; child collections (read-only in PR 1, nested editor in PR 5) | 6.4, 6.5 |
| Host guide `docs/entities.md`; `docs/architecture.md`; `docs/modules.md`; ADR-0011; CHANGELOG | 13 |

| Not in #14 | Why |
|---|---|
| File and image upload (for example a gallery) | Needs a storage port that no package has. A gallery shows as a child table with URL text fields. Follow-up issue |
| Composite primary keys | No known user. Start error in 0.4 (Q9) |
| Keyset paging | Offset paging plus an optional count is enough for 0.4 (Q7) |
| Other databases than PostgreSQL | ADR-0003 |
| A visual schema designer, scaffolding, code generation | Non-goal (`architecture.md`) |
| Entity tabs and widgets from modules | No user yet. `AddUserTab` stays for app users |
| A public grid or form component for module pages | No user yet. The pages are internal (ADR-0010 rule for pages) |

## 2. Concepts

```text
AddAdminKit(...).AddEntity<ShopDbContext, Product>("product", e => { columns, fields, filters })
   │ at the call: built-in module "entities" records entity "product"
   │   permissions entities.product.read|create|update|delete|export (only enabled operations)
   │   menu link /entities/product (group from e.MenuGroup, default "entities")
   │   actions entities.product.delete (bulk) + host actions (e.AddAction)
   │ services: AdminEntityRuntime<ShopDbContext, Product> (typed, singleton definition)
   ▼
AdminEntityCatalog (frozen with the module catalog; start checks against the EF model)
   ▼
pages /entities/{key}, /details?id=, /edit?id=, /new ──► AdminEntityService (internal, scoped)
action runner (AdminEntityRef targets)              ──►   │ permission check (database path for writes)
export endpoint /entities/{key}/export?t=<ticket>   ──►   │ child DI scope + timeout per call
                                                          │ IAdminAuditLog.WriteAroundAsync (writes)
                                                          ▼
                        handler registered?  yes ─► IAdminEntityHandler<Product> (host rules)
                                             no  ─► ShopDbContext (child scope): load, apply, SaveChanges
```

- An entity is code (expressions over `TEntity`) plus the host `DbContext` type. AdminKit keeps no
  entity data and adds no table and no migration in schema `admin`.
- The registered fields are an allowlist. AdminKit never reads or writes a property that the
  registration does not name (no mass assignment).
- One service (`AdminEntityService`) is the only path from the UI, the runner and the export
  endpoint to the host data. Every method checks the permission first (modules rule 8).
- Every read and write resolves `TContext` in a new child DI scope, so `AddDbContext`,
  `AddDbContextPool` and `AddDbContextFactory` all work, and a Blazor circuit never keeps a
  context (modules rule 13).
- The typed runtime is built once at registration from the generic expressions (sort
  delegates, filter predicates, projections, setters). No dynamic LINQ library and no reflection
  per request.

## 3. Public API sketch

`AdminKitBuilder` (package `AdminKit`) gets the entry point, as `AddUserStore` does. The
contracts that a host library can implement without EF Core go to `AdminKit.Abstractions`.

```csharp
builder.Services.AddAdminKit(o => o.UseNpgsql(cs))
    .AddEntity<ShopDbContext, Product>("product", e =>
    {
        e.DisplayName = "Products";                    // resource key or text
        e.MenuGroup = "catalog";                       // optional; a registered group ID
        e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create
                     | AdminEntityOperations.Update | AdminEntityOperations.Delete
                     | AdminEntityOperations.Export;   // default: Read only
        e.Title(p => p.Name);                          // row title in the detail header and audit UI
        e.Query(q => q.Where(p => p.Kind != ProductKind.Internal));   // base scope, every read and write

        e.Column(p => p.Name).Search().Sort();
        e.Column(p => p.Status).Filter();              // enum: Choice filter from the enum names
        e.Column(p => p.Price).Sort().Filter(AdminFilterKind.Range);
        e.Column(p => p.UpdatedAt).Sort(defaultDescending: true);

        e.Field(p => p.Name).Required().MaxLength(200);
        e.Field(p => p.Status);
        e.Field(p => p.Attributes).Json();             // jsonb text column
        e.Field(p => p.CategoryId).Reference<Category>(c => c.Name, search: c => c.Name);
        e.Field("location",
            get: p => p.Location == null ? null : new AdminLatLng(p.Location.Y, p.Location.X),
            set: (p, v) => p.Location = v is null ? null : new Point(v.Value.Lng, v.Value.Lat) { SRID = 4326 });
        e.Field(p => p.InternalNote).Sensitive();      // member-wide: masked in list, detail, audit; never exported, searched, filtered or sorted
        e.Field(p => p.Status).AuditValues();          // opt-in: audit stores the old and new value of this field

        e.Children(p => p.Translations, c => { c.Column(t => t.Language); c.Column(t => t.Title); });
        e.SoftDelete(p => p.DeletedAt);                // delete sets the time; list hides it
        e.Validate(static (p, v) => { if (p.Price < 0) v.Add("price", "PriceNegative"); });
        e.UseHandler<ProductAdminHandler>();           // optional, section 7
        e.Permission(AdminEntityOperations.Delete, AdminBuiltInRoles.Admin, sensitive: true);
        e.AddAction(new AdminActionDefinition<AdminEntityRef> { Id = "entities.product.publish", ... });
    });
```

New public types (all with XML docs and `PublicAPI.Unshipped.txt` lines; exact members are fixed
in PR 1 and PR 2):

| Package | Types |
|---|---|
| `AdminKit` | `AdminKitBuilder.AddEntity<TContext, TEntity>(string key, Action<AdminEntityOptions<TEntity>>)` (`TContext : DbContext`, `TEntity : class`); `AdminEntityOptions<TEntity>`; `AdminEntityColumn<TEntity, TValue>`; `AdminEntityField<TEntity, TValue>`; `AdminEntityChildren<TEntity, TChild>` |
| `AdminKit.Abstractions` | `AdminEntityOperations` (flags); `AdminFilterKind`; `AdminLatLng` (record struct); `AdminEntityRef(string EntityKey, string Id)`; `IAdminEntityHandler<TEntity>`; `AdminEntityChange<TEntity>`; `AdminEntityResult`; `AdminEntityValidation` |

Rules for the option methods:

- A column or field expression is a member access on `TEntity` (`p => p.Name`), or a member of an
  owned type (`p => p.Address.City`). Anything else needs the computed form
  `Field(key, get, set)`. The key of a member field is its property name in `snake_case`; a
  computed field gives its key.
- A computed `get` must translate to SQL when it is a column with `Sort`, `Filter` or `Search`
  (start check S1 in section 12). A computed field without `set` is read-only.
- **Sensitivity belongs to the member, not to one registration.** `.Sensitive()` on a field (or
  on a column, or on `e.Sensitive(p => p.Member)`) marks the member key as sensitive for every
  use: `Column`, `Filter`, `Search`, `Sort`, the form, the detail page, the export and the audit.
  Rules: the list shows `***` for the member and the list projection does not load it; the detail
  and the form show the value only to an admin with `update`; the export never has it; the audit
  never has its value (see section 8). `Search`, `Filter` and `Sort` on a sensitive member are
  start checks (E9), because they let an admin with `read` guess the value. A member that is
  sensitive on one registration and plain on another is also an E9 error.
- A field without `set` access (no public setter, a key, a store-generated value) is read-only on
  the form and is never in a write.

## 4. Permissions and pages

- Built-in module `entities` (reserved ID, like `users`), configured in `AddAdminKit` with no
  entity. Each `AddEntity` call adds, for the enabled operations only:

| Permission | Default `grantTo` | Sensitive |
|---|---|---|
| `entities.<key>.read` | Admin, Manager | no |
| `entities.<key>.create` | Admin | no |
| `entities.<key>.update` | Admin | no |
| `entities.<key>.delete` | Admin | no |
| `entities.<key>.export` | Admin | yes (bulk data out of the system) |

- `e.Permission(operation, grantTo, sensitive)` changes the defaults. Every write and the export
  also need `read`. A host action uses one of these permissions or a permission that a module
  registers.
- Key rule: `^[a-z][a-z0-9_]*$`, 1 to 40 characters, unique among entities. The permission name
  then has three segments and fits the rule of ADR-0005.
- Pages in the `AdminKit` assembly (public `.razor` pages with `[EditorBrowsable(Never)]`,
  ADR-0010): `/entities/{key}` (list), `/entities/{key}/details?id=`, `/entities/{key}/edit?id=`,
  `/entities/{key}/new`. The ID is in the query string (users spike S2: a path segment is
  decoded two times). A new internal page rule `AdminPageAccess.Entity` checks
  `entities.<key>.<verb>` with the key from the catalog (exact ordinal match), as
  `AdminPageAccess.UserType` does. An unknown key shows the not-found content.
- Menu: group `entities` (title "Data") by default; `e.MenuGroup` names any registered group (an
  unknown group stops the start).
- List state in the query string: Choice, Boolean, number and date filters, sort, page. The
  search text and Text filter values stay in component state (they can hold personal data, users
  module rule).

## 5. Reads: list, filters, paging

### 5.1 Query pipeline

For one page: child scope → `TContext` → `Set<TEntity>().AsNoTracking()` → host query filters
(kept; AdminKit never calls `IgnoreQueryFilters()` without a filter name) → `e.Query` base scope →
soft-delete filter → search → filters → sort (+ key as the last sort, so the order is stable) →
`Skip`/`Take(PageSize + 1)` → projection to the column values only (no full entity, so a large
JSON or text column is not loaded for the list) → rows of strings and typed values.

- Page size 25 by default, 100 at most (`AdminUserQuery.MaxPageSize`). Offset paging.
- Count: `e.Count = AdminEntityCount.Exact` (default) runs `CountAsync` with the same filters;
  `AdminEntityCount.None` shows "more" from the extra row. For a large table the host sets `None`
  (Q7).
- Search: `ILIKE` over the columns with `Search()`, joined with OR, pattern with `%`, `_` and `\`
  escaped; 1 to 200 characters. A text filter uses the same escape.
- Every call has `e.Timeout` (default 30 seconds, 1 second to 5 minutes) on a linked token, as a
  user store call. An exception is logged with the entity key and operation, never with search
  text or values; the page shows a general error.

### 5.2 Field and column kinds

The kind comes from the CLR type and the EF property; the host can set it.

| CLR type / EF mapping | Kind | List | Form | Filters |
|---|---|---|---|---|
| `string` | Text (`.Multiline()`) | text, cut at 200 chars | text field | contains, equals, is empty |
| `int`, `long`, `decimal`, `double` (nullable too) | Number | invariant format | number field | equals, range |
| `bool` | Boolean | yes/no | switch | equals |
| `enum` (int or string mapping) | Choice | enum name or resource key | select | one of |
| `DateTime` (UTC), `DateTimeOffset`, `DateOnly`, `TimeOnly` | Date/time | `yyyy-MM-dd HH:mm` UTC | text input `yyyy-MM-dd[ HH:mm]` UTC | range |
| `Guid` | Id | text | read-only, or a reference | equals |
| `string` mapped to `jsonb`/`json`, `JsonDocument`, `JsonElement` | Json | `{…}` | monospace text area; must parse; at most 64 KB | none |
| Foreign key + `Reference<TTarget>(display, search)` | Reference | target display text | search select (10 results, `ILIKE`) | equals |
| Computed `AdminLatLng?` | Lat/lng pair | `lat, lng` (6 decimals) | two number fields, lat −90..90, lng −180..180 | none |
| Owned type member (`p => p.Address.City`) | kind of the member | | | |

- AdminKit references no spatial library. A PostGIS `Point` (or any type) maps through a computed
  field: `get` and `set` are host code, so the host keeps its NetTopologySuite reference.
- A JSON POCO column (EF `ToJson()`) is an owned type: show its members as owned fields, or edit
  it as text with a computed `Field<string>` that serializes it.
- Other types (arrays, byte arrays, ranges, network types) stop the start unless the field is
  computed.

## 6. Detail, form and writes (default EF path)

### 6.1 Detail and form

- Detail: header (title from `e.Title`), field values, child tables, the row action bar.
  Sensitive members show `***` unless the admin has `update` (section 3, sensitivity rule).
- Form: one input per field, in registration order. The form sends only the changed fields.
  Edit and create share one page component.

### 6.2 Validation (before any permission check, handler call or audit entry)

1. Parse each submitted value for its kind (invalid text gives a field error).
2. EF model metadata: not nullable → required; `HasMaxLength`; `HasPrecision`.
3. DataAnnotations on the property: `[Required]`, `[StringLength]`, `[MaxLength]`, `[MinLength]`,
   `[Range]`, `[RegularExpression]`, `[EmailAddress]`, `[Url]` (through
   `Validator.TryValidateProperty`, BCL only).
4. Field rules from the registration (`Required`, `MaxLength`, `Range`, `Pattern`).
5. After the values are applied to the entity: `e.Validate(...)` and `IValidatableObject` on the
   entity. Errors by field key show on the fields; a key that is not a field shows on top.

Field messages are a resource key or text and are never audited.

### 6.3 Write (EF path)

In a child scope, inside `WriteAroundAsync` (section 8):

- Update: load the tracked entity by key through the base scope (`e.Query`) → not found gives
  `failed` / `not_found` → check the concurrency token from the form (if the EF model has one, for
  example `xmin` or a version column; set as `OriginalValue`) → capture `before` of the changed
  fields → apply the setters → validation step 5 → `SaveChangesAsync` → capture `after`.
  `DbUpdateConcurrencyException` gives `failed` / `conflict` and the form shows "changed by
  another user". Without a token the last write wins (documented).
- Create: `new TEntity()` (a public parameterless constructor is a start check when `Create` is
  on; else the host uses a handler), apply, validate, `Add`, `SaveChangesAsync`. The key comes
  from the database or the host default; the result entry has it as `target_id`.
- **Scope guard (all write paths).** Every write and delete target is found first through the
  read pipeline base: host query filters → `e.Query` → soft-delete filter (not deleted), by key.
  When the row is not found, the call stops with `failed` / `not_found` before any handler call,
  setter or `Remove`. This is the same rule as `GuardedWriteAsync` in `AdminUserService`: a key
  from the URL cannot reach a row outside the scope. It applies to update, delete, restore (the
  deleted row is found by the soft-delete filter that `restore` names, still inside `e.Query`),
  the `IAdminEntityHandler` path (section 7) and every runner target (section 9).
- Delete: load by key (scope guard) → `Remove` (or the soft-delete setter) → `SaveChangesAsync`. A foreign key
  violation (`23503`) gives `failed` / `in_use` and a clear message.
- The host's own `SaveChanges` overrides, interceptors and domain event dispatch run as usual,
  because AdminKit uses the host context.

### 6.4 Soft delete

`e.SoftDelete(p => p.DeletedAt)` (`DateTime?`, `DateTimeOffset?` or `bool`): delete sets the value
(UTC now from `TimeProvider`, or true); the list hides deleted rows. With
`e.SoftDelete(..., queryFilterName: "SoftDelete")` (EF Core 10 named filters) the list has a
"show deleted" filter (`IgnoreQueryFilters(["SoftDelete"])`, other host filters stay) and a
row action `entities.<key>.restore` (permission `delete`). Without a name AdminKit never ignores
the host filters.

### 6.5 Child collections

- PR 1: `e.Children(p => p.Items, c => ...)` shows a read-only table on the detail page (loaded
  with `Include` on the detail query only, at most 200 rows, "more" text after that).
- PR 5: nested editor `c.Editable()`: add, change and remove rows in the parent form; one
  `SaveChangesAsync` for the graph; audit `children.<name>` with added, removed and changed rows
  (keys and changed values). A handler gets the child changes in `AdminEntityChange`.

## 7. Host write hook: `IAdminEntityHandler<TEntity>`

For hosts that keep writes behind their own commands, unit of work and domain rules.

```csharp
public interface IAdminEntityHandler<TEntity> where TEntity : class   // AdminKit.Abstractions
{
    Task<AdminEntityResult> CreateAsync(AdminEntityChange<TEntity> change, CancellationToken ct);
    Task<AdminEntityResult> UpdateAsync(AdminEntityChange<TEntity> change, CancellationToken ct);
    Task<AdminEntityResult> DeleteAsync(AdminEntityChange<TEntity> change, CancellationToken ct);
}

public sealed class AdminEntityChange<TEntity> where TEntity : class   // created by AdminKit only
{
    public string? Id { get; }                                   // null for create
    public IReadOnlyDictionary<string, object?> Values { get; }  // changed field key -> typed value
    public object? OriginalVersion { get; }                      // concurrency token from the form
    public string? Reason { get; }
    public void ApplyTo(TEntity entity);                         // runs the registered setters
}

public sealed class AdminEntityResult   // Success(id) | NotFound() | Invalid(errors) | Conflict() | Rejected(message)
```

- `e.UseHandler<THandler>()` registers `THandler` keyed scoped by the entity key. When a handler
  is registered, AdminKit never writes through the `DbContext` for that entity. Reads still use
  the `DbContext` (list, detail, export).
- Before a handler method runs, AdminKit applies the scope guard (section 6.3): it reads the row
  by key through the base scope; a missing or soft-deleted row gives `not_found` and the handler
  is not called. For create there is no row to find. The handler can rely on this check but must
  still keep its own rules.
- AdminKit does steps 1 to 4 of the validation, the permission check, the audit wrapper, the
  timeout and the child scope; the handler does the rest (its own validation returns
  `Invalid`). `Values` holds only registered, changed, validated fields.
- The handler gets `IAdminContext` by injection (actor, IP, correlation ID).
- `before`/`after` for the audit (only fields with `AuditValues()`; other changed fields give
  names only): AdminKit reads the registered fields of the row before the call
  and again after a success (two reads, outside the host transaction, so a parallel write can
  show in the diff; documented).
- Only the enabled operations are called. A handler for an entity with `Update` only implements
  the other two methods with `Rejected` (the start does not require them to throw).

## 8. Audit

- The host `DbContext` is not in the AdminKit transaction (other connection, maybe another
  database role). So every write uses `IAdminAuditLog.WriteAroundAsync` with a result mapper, as
  the users module does: `attempted`, the write, then `succeeded` or `failed` (Q3).
- Action: `entities.<key>.create|update|delete|restore`; target type `entities.<key>`; target ID
  the key as invariant text; the reason (optional for create and update, required for delete and
  for actions with `RequiresReason`).
- Diff shape (as `AuditValues` is false by default in the users module): by default `after` is
  `{ "changed": [keys] }` with the names of the changed fields and no values. A field with
  `.AuditValues()` (opt-in for each field) also stores `values: { key: value }` for that field in
  `before` and `after`. Create: `after.changed` has the set field names. Update: names of
  changed fields. **Delete: the target ID and the row title (`e.Title`) only**, no field
  names or values. Host entities can hold personal data and the audit table is append-only with
  long retention, so no value is stored without an opt-in. `.AuditValues()` on a sensitive member
  is a start check (E9). Opted-in values still pass the existing redactor (`[AdminAuditRedact]`
  members and the name rules are `***`); the 16 KB limit applies. JSON fields are stored as
  JSON, computed fields by their key (Q4). The title is not a sensitive member (E9 checks it).
- Failure reasons: `not_found`, `invalid (<keys>)`, `conflict`, `in_use`, `rejected`, or the
  exception type name. Validation failures from step 1 to 4 write nothing (no write was tried).
- Export: one entry `entities.<key>.export` (`WriteAroundAsync`) with `after`
  `{ "rows": n, "columns": [keys], "filters": [keys] }` (no filter values, no search text).
- Reads are not audited (users module Q5).

## 9. Row and bulk actions

- The runner and the bar get a second target type `AdminEntityRef(EntityKey, Id)`. V14 becomes
  "the target type is `AdminUserRef` or `AdminEntityRef`"; `AdminActionDefinition<TTarget>` gets
  `EntityKey` (null = no entity; required for `AdminEntityRef`). No break: a new member and a
  wider check.
- `e.AddAction(definition)` adds an action to the entity (ID `entities.<key>.<verb>`). A module
  can add one with `IAdminModuleBuilder.AddAction<AdminEntityRef>` and `EntityKey` set; the ID
  then starts with its module ID.
- Each target of a row or bulk action passes the scope guard (section 6.3) before the action
  handler runs: an ID outside `e.Query`, or soft-deleted, is `failed` / `not_found` for that
  target and the handler is not called.
- Built-in: `entities.<key>.delete` as a bulk action (permission `delete`, confirmation,
  reason), and `restore` (section 6.4).
- The runner rules stay: at most 100 targets, the permission per target on the database path,
  `attempted` and result entries per target, a failed target does not stop the run.
- The list gets a selection column and the bulk bar; each row and the detail page get the row bar.

## 10. CSV export

- The first admin endpoint (ADR-0006 note: "the first user is an export"). Internal, not a
  public `MapAdminEndpoints` API yet.
- Flow: the list page calls `AdminEntityService.PrepareExportAsync(query)` → permission
  `export` (database path, MFA session) → a ticket (32 random bytes, base64url) in
  `IMemoryCache` for 60 seconds, bound to the admin ID and security stamp, with the query →
  the browser opens `GET /admin/entities/{key}/export?t=<ticket>` (no filter text in the URL,
  no CSRF effect: the ticket is single use and bound to the session).
- The endpoint (admin cookie scheme, `AdminKit` policy) uses up the ticket, checks the permission
  again, and streams `text/csv; charset=utf-8` with a BOM: `AsNoTracking().AsAsyncEnumerable()`
  over the same pipeline as the list (no paging), the export columns (default: list columns; a
  sensitive member never), `Content-Disposition: attachment; filename="<key>-<utc>.csv"`,
  `Cache-Control: no-store`.
- RFC 4180 quoting. CSV injection (OWASP): a cell that starts with `=`, `+`, `-`, `@`, tab or
  carriage return gets a leading `'`. The rule is by cell origin, not by CLR type: every cell
  that is not a number or a date that AdminKit itself formatted gets the check. This covers text
  columns, reference display text (the target `display` value), computed string values, enum
  names, JSON text and child text. Numbers and dates are written by AdminKit in invariant
  format, so a negative number is not text with a prefix. A computed value that the host
  returns as a number is formatted by AdminKit; one that is a string gets the prefix rule.
- Limit: `e.ExportMaxRows` (default 100,000, at most 1,000,000); the file then ends and the audit
  `after` has `"truncated": true`. The timeout is `e.ExportTimeout` (default 5 minutes).

## 11. Start checks (one `OptionsValidationException`, with the other module checks)

| # | Check |
|---|---|
| E1 | Key rule, unique key; display name not empty; `Timeout` and export limits in range |
| E2 | `TContext` is registered (as a context, pool or factory); `TEntity` is an entity type of its model with exactly one key property (Guid, int, long, string) |
| E3 | Every member column and field maps to a mapped, non-shadow property of `TEntity` or of an owned type; the kind is supported (5.2) |
| E4 | Writable fields have a setter; `Create` needs a public parameterless constructor unless a handler is registered |
| E5 | `Reference<TTarget>`: the field is a foreign key to `TTarget` in the model |
| E6 | `SoftDelete` member type; a filter name exists in the model when given |
| E7 | `MenuGroup` is registered; action IDs, permissions and `EntityKey` (V13, V15, wider V14) |
| E8 | Handler type implements `IAdminEntityHandler<TEntity>` |
| E9 | A sensitive member (section 3) has no `Search`, `Filter`, `Sort`, export column or `AuditValues()` registration, in any registration of the entity; `Title` is not a sensitive member |

The model checks read `context.Model` in a scope at start (no database query). A computed column
with `Sort`, `Filter` or `Search` is checked for translation by `ToQueryString()` on a sample
query (no database round trip; spike S1).

## 12. Spikes (before PR 1 code)

- S1: EF Core 10 + Npgsql translate the generic pieces: a projection to `object?[]` of the column
  expressions, `ILIKE` with escape, `OrderBy` over a member of an owned type, and `ToQueryString`
  as a translation check at start. Fallback: project to the full entity for the list.
- S2: A child scope `TContext` with `AddDbContextPool` from a circuit: no context leaks between
  operations, and a slow host query stops at the timeout.
- S3: A streamed CSV response from an endpoint in the admin branch with the existing security
  headers and antiforgery (a GET with a ticket needs no token).

## 13. PR split and version impact

| PR | Content | Depends on |
|---|---|---|
| 1 | Registration API, `entities` module, catalog, start checks E1–E7 (reads), list (search, filters, sort, paging, count mode), detail with read-only children, menu, page access, deny matrix rows; sample entity; `docs/entities.md` (reads); spikes S1, S2 | main |
| 2 | Form, validation, EF write path (create, update, delete), concurrency, soft delete, audit diff | PR 1 |
| 3 | `IAdminEntityHandler<TEntity>`, reference field picker, computed lat/lng form input | PR 2 |
| 4 | Runner and bar for `AdminEntityRef`, bulk delete, host actions; CSV export endpoint (S3); the "show deleted" list filter and the `restore` row action of a named soft-delete filter (section 6.4; moved from PR 2) | PR 2 |
| 5 | Nested child editor (`c.Editable()`); may move to 0.5 (Q8) | PR 2 |

- PR 3 and PR 4 can run in parallel after PR 2 (disjoint files except `PublicAPI.Unshipped.txt`
  and `CHANGELOG.md`).
- Tests per PR: unit (expression compile, filters, CSV writer and injection rule, diff
  (names only by default, opt-in values, delete title only), sensitive-member masking and E9, scope
  guard `not_found` for update, delete, handler and runner targets, CSV injection for reference and
  computed text, redaction), bUnit (grid, form, field kinds, permission hides buttons), integration with a
  test-only host `DbContext` in schema `app` of the Testcontainers database (Guid and int keys,
  enum, `jsonb`, owned type, child collection, named soft-delete filter, `xmin` token, a pair
  field without a spatial library), deny matrix for every entity page, action and the export,
  and a browser style test (360 and 1280 px, light and dark) for the list, detail and form pages.
- Version: only new public API, no schema `admin` migration, no break → minor version **0.4.0**
  after PR 4 (PR 5 in 0.4.0 if merged before the tag). The wider V14 is no break for a host that
  starts on 0.3.
- Docs in the same PRs: `docs/architecture.md` (Entities section, packages table, test strategy),
  `docs/modules.md` (rule 14 for entity actions), `docs/entities.md` (host guide),
  ADR-0011 to ACCEPTED in PR 1, CHANGELOG entries.

## 14. Open questions (defaults in bold)

| # | Question | Default |
|---|---|---|
| Q1 | Package: `AdminKit` or a new `AdminKit.EntityFrameworkCore`? | **`AdminKit`**: it already has EF Core and MudBlazor (ADR-0008), so a package adds no isolation, only one more version to align. Contracts without EF types in `AdminKit.Abstractions` (ADR-0011) |
| Q2 | Registration on `AdminKitBuilder` (built-in module `entities`, permissions `entities.<key>.*`) or per host module (`<module>.<key>.*`)? | **`AdminKitBuilder`**: `IAdminModuleBuilder` is in Abstractions and cannot name `DbContext`; one route prefix avoids route clashes. Module-scoped entities later, without a break |
| Q3 | Audit: attempted + result around the host write, or one transaction with the host write? | **Attempted + result** (`WriteAroundAsync`). A shared transaction needs the same database, a role with rights on both schemas and a host context on the AdminKit connection; possible opt-in later |
| Q4 | Audit values of changed fields by default, or only for opted-in fields (users module)? | **Changed field names only**; values per field with `.AuditValues()` (same default as the users module `AuditValues` = false); delete stores the ID and the title only; sensitive members never have values |
| Q5 | Default operations | **Read only**; the host enables writes and export |
| Q6 | Export | **Sensitive permission, ticket endpoint, 100,000 rows** |
| Q7 | Large tables | **Exact count by default, `AdminEntityCount.None` per entity; offset paging**; keyset paging in a later issue |
| Q8 | Nested child editor and file upload | **Editor in PR 5 (0.4 if ready, else 0.5); upload out of scope** (follow-up issue for a storage port) |
| Q9 | Composite keys | **Not supported in 0.4** (start error) |
| Q10 | Delete permission sensitive by default? | **No** (MFA is already required for all admins by default); the host can set it |
