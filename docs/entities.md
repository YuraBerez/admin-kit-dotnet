# Host entities

AdminKit can show and change the entities of your own EF Core `DbContext` in the admin: a list
with search, filters, sort and paging, a detail page, and a form to create, change and delete rows. You register each entity in code. AdminKit adds no
table and no migration for it. Decision: [ADR-0011](adr/0011-entity-crud-host-dbcontext.md).
Plan: [plans/entity-crud.md](plans/entity-crud.md).

Status (0.4, in progress): reads (list and detail page), writes (create, update, delete, soft
delete and restore), the write handler, the reference picker and the lat/lng inputs, row and
bulk actions, and the CSV export are available.

## Register an entity

Chain `AddEntity` on the `AddAdminKit(...)` call. The first type argument is your context, the
second is the entity type.

```csharp
builder.Services.AddDbContext<ShopDbContext>(o => o.UseNpgsql(connectionString));

builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString)) // or UseSqlServer, UseSqlite
    .AddEntity<ShopDbContext, Product>("product", e =>
    {
        e.DisplayName = "Products";                        // a strings key or text
        e.Title(p => p.Name);                              // the header of the detail page
        e.Query(q => q.Where(p => !p.Internal));           // the base scope of every read

        e.Column(p => p.Name).Search().Sort();
        e.Column(p => p.Status).Filter();                  // an enum: a choice filter
        e.Column(p => p.Price).Sort().Filter(AdminFilterKind.Range);
        e.Column(p => p.Warehouse.City).Search();          // a member of an owned type
        e.Column(p => p.UpdatedAt).DefaultSort(descending: true).Filter();

        e.Field(p => p.Name);
        e.Field(p => p.Attributes);                        // jsonb: shown as JSON
        e.Field(p => p.PurchasePrice).Sensitive();
        e.Field("location", p => p.Location == null ? (AdminLatLng?)null : new AdminLatLng(p.Location.Y, p.Location.X));

        e.Children(p => p.Variants, c =>
        {
            c.Label = "Variants";
            c.Column(v => v.Sku, "SKU");
            c.Column(v => v.Stock);
        });
    });
```

The sample host registers the entity `product` in
[`samples/AdminKit.Sample/Program.cs`](../samples/AdminKit.Sample/Program.cs).

### The key

The key (`"product"`) is the route segment (`/admin/entities/product`) and the permission scope.
Use `^[a-z][a-z0-9_]*$`, 1 to 40 characters. Each entity has its own key.

### The context

Register the context with `AddDbContext`, `AddDbContextPool` or `AddDbContextFactory`. AdminKit
gets a new context for each read, in a new DI scope. A Blazor circuit never keeps a context.

The entity must be an entity type of the context with exactly one key property of type `Guid`,
`int`, `long` or `string`. Composite keys are not supported.

### Columns and fields

- A **column** is in the list. A **field** is on the detail page. Without fields, the detail
  page shows the columns.
- `Column(p => p.Name)` and `Field(p => p.Name)` take a property, or a property of an owned type
  (`p => p.Warehouse.City`). The key is the member path in snake case (`warehouse_city`). The
  default label is the member name in sentence case ("Updated at"). Change it with `.Label(...)`.
- `Column(key, expression)` and `Field(key, expression)` add a computed value. A computed column
  with `Sort`, `Filter` or `Search` must translate to SQL; the start checks it.
- The registration is an allowlist. AdminKit reads no other member of the entity. The list query
  selects only the key and the columns, not the full entity.

### Value kinds

| CLR type | List | Filters |
|---|---|---|
| `string` | text, cut at 200 characters | contains (default), exact |
| `int`, `long`, `short`, `byte`, `uint`, `ulong`, `decimal`, `double`, `float` | invariant number | exact (default), range |
| `bool` | Yes or No | exact |
| `enum` | the name, through your strings | exact (a select with the names) |
| `DateTime`, `DateTimeOffset` | `yyyy-MM-dd HH:mm`, UTC | range |
| `DateOnly`, `TimeOnly` | `yyyy-MM-dd`, `HH:mm` | range |
| `Guid` | text | exact |
| `string` mapped to `json` or `jsonb`, `JsonDocument`, `JsonElement` | `{…}` (detail page: the JSON) | none |
| `AdminLatLng` (computed) | `lat, lng` with six decimals | none |
| Foreign key with `.Reference<TTarget>(display)` | the display text of the target row | exact (the key) |

Another type (an array, `byte[]`, a range type) stops the start. Use a computed value for it.
AdminKit references no spatial library: map a PostGIS point with a computed `AdminLatLng` field.

### References

```csharp
e.Title(c => c.Name);                                   // on the target entity
e.Field(p => p.CategoryId).Label("Category");           // found from the EF model, no Reference call
e.Field(p => p.CategoryId).Reference<Category>(c => c.Code, search: c => c.Name);   // or set it by hand
e.Field(p => p.CategoryId).NoReference();               // keep the plain key
```

- **Implicit.** A foreign key field gets a reference without a call when it is a plain property of
  the entity that is the only column of a foreign key to another registered entity of the same
  context, the target has a `Title`, and the key types match. The display and search text is the
  title of the target. The detail page, and a column with the same key as the field, show the title
  instead of the key, and the form has a picker. `.Reference<T>` on the field wins over this.
  `.NoReference()` turns it off for the field. A column that has no field with its key is not
  discovered: it stays a key.
- **Skipped without an error.** The field stays a plain key for a composite foreign key, a shadow
  foreign key (no property, so no field), a property of an owned type, a target that is not a
  registered entity of the same context, a target without `Title`, and a key of another type. A
  self-reference (a tree) works with one level and no recursion. A cycle between two entities
  works: the display never follows a reference.
- `.Reference<TTarget>(display, search)` on a foreign key field sets the target by hand. The
  field must be a foreign key property of the entity to `TTarget`, with one column, and `TTarget`
  must be an entity type of the same context. The start checks it, also for an implicit reference.
- **The picker** shows 10 target rows at a time whose `search` text contains the typed text
  (case-insensitive), in `display` order, and has a "Show more" option for the next 10. A new
  keystroke cancels the older request. The list never has all rows.
- AdminKit reads the target rows through the same context, without tracking: one query for each
  reference column of a list page.
  - When `TTarget` is also a registered entity of the same context, the reads use its base
    scope: your query filters, its `e.Query` and its soft-delete filter. The admin then also
    needs `entities.<target>.read`. Without it, the list, the detail page and the form show only
    the short key, the form has no search box, and the service refuses a search.
  - When `TTarget` is not registered, only your query filters apply. Register the target (with
    `Read` only, if you like) to limit the rows that the picker shows.
- A key without a visible target row (outside the scope, deleted, or hidden by a query filter)
  shows "(deleted)" and the short key to an admin who may read the target, and only the short key
  to one who may not. For a registered target, an admin who may read it gets a link to the row.
- The picker needs `entities.<key>.read` and `.create` or `.update`. It is not audited. Do not
  show a sensitive value as `display`. When the target is a registered entity, a `display` or a
  `search` that reads one of its sensitive members stops the start.

### Select fields

A select field has a fixed set of values. The form shows a select (`AdminSelect`), not a text box.

```csharp
e.Field(p => p.Icon)
    .Option("star", "IconStar")                 // a value and a strings key or text
    .Option("heart", "IconHeart")
    .NoneOption("IconNone");                    // the label of "none" for a field that can be empty

e.Field(p => p.CategoryCode).Options(async (services, cancellationToken) =>
{
    var db = services.GetRequiredService<CatalogDbContext>();
    return await db.Categories.OrderBy(c => c.Name)
        .Select(c => new AdminEntityOption<string?>(c.Code, c.Name))
        .ToListAsync(cancellationToken);
});
```

- `.Option(value, label)` adds one option. Call it once for each option, in the order to show.
  `.Options(source)` gets the options from your code: AdminKit calls it in a new service scope,
  with the entity timeout, each time a page, a write check or MCP needs the options. Keep it fast.
  The source can give at most 1,000 options; AdminKit leaves out a null value and a repeated value.
  Use `Option` or `Options`, not both.
- A label is a strings key or text, the same as the other labels of the registration.
- **A source is your code, and AdminKit does not check permissions on what it reads.** Its labels
  show to every admin who can read this entity (the form, the list, the detail page, the filter)
  and to MCP `describe_entity`. This is not like `.Reference<TTarget>`, which hides a target that
  the admin may not read. A source that reads another table shows its rows to an admin without the
  permission of that table. So give only labels that this audience may see, or check the
  permission in the source (`IAdminAuthorization` and the `IAdminContext` of the admin are in its
  scope). For a link to a row that follows the permission of its entity, use `.Reference`.
- A field that can be empty (a nullable member without `.Required()`) has a "none" option. It
  sets null. Its default label is "—"; `.NoneOption(label)` changes it.
- **The server checks the value.** Each value that is not null must be one of the options, on
  every write channel (the form and MCP `create_row` and `update_row`). A value that is not an
  option gives `Invalid` with the message "Choose one of the options." and the code
  `not_an_option`. The check runs after the permission check, because a source is your code.
- An option source that fails or times out stops the form with the load error. The list and the
  detail page then show the stored values.
- A stored value that is no longer an option shows as it is, so the edit form keeps it. The edit
  form sends only changed fields.
- The list, the detail page, and a column with the same key show the option label. The CSV
  export and the MCP read tools have the stored value.
- A column with the same key as a select field has a select filter (exact) with the options.
- For text, numbers, enums and IDs. Not with `.Reference`, `.Multiline()` or a JSON value (start
  check). An enum field with options allows only those values, so you can offer part of an enum.

### Status chips

A status-chip column shows a value as an `AdminStatusChip`: an icon, a tone and a label.

```csharp
e.Column(p => p.Status).Filter()
    .Chip(CampaignStatus.Running, AdminStatusTone.Success, "Running")
    .Chip(CampaignStatus.Paused, AdminStatusTone.Warning)              // the usual text: the enum name
    .Chip(CampaignStatus.Ended, AdminStatusTone.Error, "Ended")
    .ChipDefault(AdminStatusTone.Neutral);                             // the other values
e.Column(p => p.IsEnded).Chip(true, AdminStatusTone.Error, "Ended").Chip(false, AdminStatusTone.Success, "Live");
```

- `.Chip(value, tone, label)` maps one value. The tones are the four tones of `AdminStatusTone`
  (`Neutral`, `Success`, `Warning`, `Error`). The label is a strings key or text; without it the
  chip shows the usual text of the value (the enum name, the option label of a select field).
  Map each value once.
- A value without a `Chip` call shows a chip with the tone of `.ChipDefault(tone)` (default
  `Neutral`) and its usual text. An empty value shows "—" without a chip, unless you map `null`.
- The list and the detail page show the chip. A field with the same key as the column shows the
  chip on the detail page. The CSV export has the label as plain text (with the CSV injection
  rule of text). MCP `search_rows` and `get_row` return the stored value.
- A filter of a chip column is a select of the mapped values, unless a select field with the same
  key gives the options. A chip column cannot have a `Contains` or a `Range` filter, and a JSON or
  a pair value cannot have chips (start check).

A `DateTime` filter value is UTC. For a `timestamp without time zone` column, AdminKit sends it
without a kind. A date without a time is the start of the day; as the upper limit of a range, it
is the end of the day.

### The list

- **Search**: the columns with `.Search()` (text only), joined with OR. The characters `%`, `_`,
  `[` and `\` in the search text have no special meaning. The search uses the provider of your
  context, not the AdminKit database: `ILIKE` on PostgreSQL (case-insensitive); `LIKE` on the other
  providers, which follows the collation of the column on SQL Server (usually case-insensitive)
  and ignores the case of ASCII letters only on SQLite.
- **Write errors** (`duplicate`, `in_use`, a missing reference) are read from the database error
  of the provider of your context: PostgreSQL, SQL Server and SQLite. Another provider gives the
  general save error.
- **Filters**: `.Filter()` or `.Filter(AdminFilterKind.Range)`.
- **Sort**: `.Sort()` lets the admin sort by the column. `.DefaultSort(descending)` sorts when
  the admin chose no sort. The key is always the last sort, so the order is stable.
- **Paging**: 25, 50 or 100 rows. `e.Count = AdminEntityCount.Exact` (default) counts the rows.
  For a large table, set `AdminEntityCount.None`: the list then shows only "Page n" and a next
  button. When to switch: [performance-1x.md](performance-1x.md).
- **Query string**: the choice, Boolean, number and date filters, the sort and the page are in the
  URL. The search text and the text and ID filters are not, because they can hold personal data.
- **Timeout**: `e.Timeout` (default 30 seconds, 1 second to 5 minutes) for each database call.

### The base scope

`e.Query(q => ...)` applies to every read. Your global query filters also stay on. A row outside
the scope is "not found", also when the admin types its ID in the URL.

### Sensitive members

`.Sensitive()` on a column or a field, or `e.Sensitive(p => p.Member)`, marks the member for
every use:

- The list shows `***`. The list query does not read the member.
- The detail page shows the value only to an admin with `entities.<key>.update`. For other
  admins, the query does not read it.
- The member cannot have `Search()`, `Sort()` or `Filter()`, and the title cannot read it. These
  would let an admin with `read` guess the value. The start stops.
- A computed value that reads a sensitive member is sensitive too.
- The `display` and `search` of a `Reference<T>` to a registered entity cannot read a sensitive
  member of that entity (its text shows on the list and in the export, and the picker searches it).
- If you register the member two times, mark both registrations, or use `e.Sensitive(...)`.

### Children

`e.Children(p => p.Variants, c => ...)` shows a read-only table on the detail page, ordered by the
child key, at most 200 rows. The navigation must be a collection navigation of the entity. An owned
collection (`OwnsMany`) is ordered by its key too: the owner key and the ordinal that EF Core adds.

## Writes

Enable the operations that the admin offers:

```csharp
e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create
             | AdminEntityOperations.Update | AdminEntityOperations.Delete;

e.Field(p => p.Name).Required().MaxLength(200);
e.Field(p => p.Code).Pattern("[A-Z]{3}-[0-9]+", "CodeFormat");   // the whole text must match
e.Field(p => p.Price).Range(0m, 10_000m).AuditValues();           // the audit keeps the old and new price
e.Field(p => p.Description).Multiline();
e.Field("location",
    get: p => p.Location == null ? (AdminLatLng?)null : new AdminLatLng(p.Location.Y, p.Location.X),
    set: (p, v) => p.Location = v is null ? null : new Point(v.Value.Lng, v.Value.Lat) { SRID = 4326 });
e.SoftDelete(p => p.DeletedAt);                                    // delete sets the time
e.Validate((p, v) =>
{
    if (p.Status == ProductStatus.Active && p.Price == 0)
    {
        v.Add("price", "PriceRequiredWhenActive");                 // a strings key or text
    }
});
```

### The form

- `/admin/entities/<key>/new` needs `entities.<key>.create`; `/admin/entities/<key>/edit?id=`
  needs `entities.<key>.update`. The list shows "New" and the detail page shows "Edit" and
  "Delete" only to an admin with the permission.
- The form has one input per field, in registration order. Without fields, there is no form.
- The form writes only the registered fields that have write access. AdminKit never sets another
  member (no mass assignment). These fields are shown but not written: a member without a public
  setter, a computed field without `set`, a value that the database generates on update, a
  concurrency token, and a key that the database generates. A key that the database does not
  generate (for example a `string` code) is written on create only.
- The edit form sends only the changed fields. The reason is optional.
- A `DateTime` field has a calendar and a time input. It shows and reads the time in the admin time zone
  (`AdminKitOptions.Dashboard.TimeZone`, UTC by default) and stores UTC; a time that a clock change
  skips is not valid. The list and the detail page show the same zone. Filters and the CSV export use UTC.
  A `DateOnly` field has a calendar, a `TimeOnly` field has a time input. A key that the form cannot
  change shows as the short ID with a copy button; a new row has a text input with the GUID format
  hint. A JSON field must parse and have at most 64 KB.
  A computed `AdminLatLng` field has two number inputs: latitude (−90 to 90) and longitude (−180
  to 180). Fill both, or clear both for no value.
- A reference field has a search select (see [References](#references)).
- A changed form asks "Leave without saving?" before a link click leaves it (Stay or Leave), and the
  browser asks before the tab closes. Save never asks. After a lost connection the page starts
  new, without the changes and without the guard.

### Validation

AdminKit checks a value in this order. The first error shows on the field.

1. The text parses for the kind of the field.
2. The EF model: a property that is not nullable is required; `HasMaxLength`; `HasPrecision`.
3. The DataAnnotations of the property: `[Required]`, `[StringLength]`, `[MaxLength]`,
   `[MinLength]`, `[Range]`, `[RegularExpression]`, `[EmailAddress]`, `[Url]` and others.
4. The rules of the field: `Required()`, `MaxLength(n)`, `Range(min, max)`, `Pattern(regex, message)`.
5. After the values are set on the row, before the save: `e.Validate(...)` and
   `IValidatableObject` on the entity. An error with a field key shows on the field; an error
   with an empty key, or a key that is not a field, shows above the form.

A failure of steps 1 to 4 writes nothing and no audit entry. A failure of step 5 is audited as
`invalid (<keys>)`. Messages are never audited.

### Concurrency

When the EF model has a concurrency token (for example the PostgreSQL `xmin` column, or a version
column with `IsConcurrencyToken()`), the edit form sends the token value that it loaded. If
another admin or process changed the row after that, the save stops and the form says so. Without
a token, the last write wins.

```csharp
modelBuilder.Entity<Product>()
    .Property<uint>("Version").HasColumnName("xmin").HasColumnType("xid")
    .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
```

### Delete and soft delete

- A delete needs a reason. Without `SoftDelete`, AdminKit removes the row. When another row
  refers to it (a foreign key), the delete stops with "Other rows refer to this row".
- `e.SoftDelete(p => p.DeletedAt)` (a `DateTime?` or `DateTimeOffset?`, or a `bool`): a delete
  sets the UTC time of now (or true). The list, the detail page and every write skip a deleted row.
- `e.SoftDelete(p => p.DeletedAt, queryFilterName: "SoftDelete")` names an EF Core 10 named query
  filter of the entity; the start checks that the model has it. With a filter name and `Delete`
  in `e.Operations`, the list has a "Show deleted" switch (`?deleted=true`) for an admin with
  `entities.<key>.delete`. It shows only the deleted rows: AdminKit ignores only the named filter
  (`IgnoreQueryFilters(["SoftDelete"])`); your other query filters and `e.Query` stay on. A
  deleted row has the row action `entities.<key>.restore` (permission `delete`, confirmation and
  reason), which clears the member (null, or false) and is audited with the row title. Without a
  filter name AdminKit never ignores your query filters, so there is no "Show deleted" and no
  restore. An entity with `UseHandler` has no restore and no "Show deleted" either: a restore is
  a write, and the handler has no restore method.
- The soft-delete member cannot be a field that the form can write (start check).
- A create or an update that refers to a row that does not exist (a foreign key) stops with "A
  row that this row refers to does not exist" and is audited as `invalid`.
- AdminKit tracks the row of every write itself, also when your context uses `NoTracking` by
  default or `e.Query` calls `AsNoTracking()`.

### Scope

Every update and delete first finds the row through your query filters, `e.Query` and the
soft-delete filter. A row outside the scope, or a deleted row, is "not found": AdminKit sets no
value and calls no `SaveChanges`, also when the admin types the ID in the URL.

### Your SaveChanges

AdminKit writes through your context, in a new DI scope for each write. Your `SaveChanges`
overrides, interceptors and domain events run as usual.

### Your own write rules: a handler

If your writes go through your own commands, unit of work and domain rules (for example a Clean
Architecture host with private setters), register a handler. AdminKit then never writes the entity
through the context. The list, the detail page and the export still read through it.

```csharp
e.Field(x => x.Name).Required().Editable();   // a private setter: written through the handler
e.Field(x => x.ChangedBy);                     // a private setter, not Editable(): shown only
e.UseHandler<SupplierAdminHandler>();

public sealed class SupplierAdminHandler(SupplierCommands commands, IAdminContext admin)
    : IAdminEntityHandler<Supplier>
{
    public async Task<AdminEntityResult> CreateAsync(AdminEntityChange<Supplier> change, CancellationToken ct)
    {
        try
        {
            var id = await commands.RegisterAsync((string)change.Values["name"]!, admin.Actor.Id, ct);
            return AdminEntityResult.Success(id.ToString("D"));
        }
        catch (SupplierRuleException ex)
        {
            return AdminEntityResult.Invalid(new Dictionary<string, string> { [ex.Field] = ex.Message });
        }
    }

    public async Task<AdminEntityResult> UpdateAsync(AdminEntityChange<Supplier> change, CancellationToken ct) =>
        await commands.ChangeAsync(Guid.Parse(change.Id!), change.Values, admin.Actor.Id, ct)
            ? AdminEntityResult.Success()
            : AdminEntityResult.NotFound();

    public Task<AdminEntityResult> DeleteAsync(AdminEntityChange<Supplier> change, CancellationToken ct) =>
        Task.FromResult(AdminEntityResult.Rejected("SupplierDeleteNotAllowed"));
}
```

- `AddEntity` registers the handler as a keyed scoped `IAdminEntityHandler<TEntity>` with the
  entity key. It runs in a new DI scope for each write, with the entity timeout. Inject
  `IAdminContext` for the actor, the IP address and the correlation ID.
- AdminKit still does: the field checks (validation steps 1 to 4), the permission check, the
  scope guard (an update or a delete of a row outside the scope, or deleted, is "not found" and
  the handler is not called), and the audit. Your handler does the rest: its own checks, the
  change and the save. `e.Validate` and `IValidatableObject` run on the EF path only.
- `change.Values` has the changed fields by key (every set field on create), typed for the field.
  `change.ApplyTo(entity)` runs the registered setters (a member with a public setter, or a
  computed `set`); read a member without a public setter from `Values`.
  `change.OriginalVersion` has the concurrency token values that the form loaded: compare them and
  return `Conflict()` for a stale row.
- With a handler, a member field without a public setter is written only when it has
  `.Editable()` (a generated key, a generated value and a token stay read-only). Without it, the
  field is shown and never sent. `Editable()` without a handler, or on a computed field, stops the
  start. `Create` needs no public parameterless constructor. `SoftDelete` hides the deleted rows from the list and the scope guard; your
  `DeleteAsync` decides how to delete.
- Results: `Success(id)` (a create returns the key of the new row; without it the form opens the
  list), `NotFound()`, `Invalid(fieldErrors, message)`, `Conflict(message)` and
  `Rejected(message)`. Messages are strings keys or text; they show on the form and are never
  audited. An exception is audited as a failure with its type name, and the form shows a general
  error.
- For the audit values (`AuditValues()`), AdminKit reads the row before the call and again after
  a success. The two reads are outside your transaction, so a parallel write can show in the diff.
  When the read after a success fails (it has a time limit of 5 seconds), the write is still a
  success: the audit `after` has the changed keys and `"after_values": "unavailable"`.
- AdminKit calls only the methods of the enabled operations. Return `Rejected(...)` from the
  others.

### Audit

Each write has an `attempted` entry and a result entry: `entities.<key>.create`, `.update` or
`.delete`, target type `entities.<key>`, the row key as the target ID (for a create, on the result
entry).

- By default the audit stores only the keys of the changed fields: `{ "changed": ["name", "price"] }`.
- `.AuditValues()` on a field also stores its old and new value (`values`). It is not allowed on a
  sensitive member. The values pass the audit redaction.
- A delete stores only the row title: `{ "title": "Desk lamp" }`.
- Failure reasons: `not_found`, `invalid (<keys>)`, `conflict`, `in_use`, `duplicate`,
  `rejected` (a handler), or the exception type name.

## Row links

A row link opens a page of your own for one row. It shows as a link button in the actions column of
the list and in the row bar of the detail page:

```csharp
e.AddRowLink(
    "Media",                                // a key of the AdminKit strings or a text
    "/admin/places/media?id={id}",          // a relative URL with {id}
    icon: null,                             // optional Material icon (SVG path string)
    permission: "places.media.read");       // optional registered permission
```

- `{id}` is replaced with the row key as invariant text, URL-encoded with `Uri.EscapeDataString`.
- `AddRowLink` throws `ArgumentException` when the template has no `{id}`, has a scheme
  (`https:`, `javascript:`), starts with `//`, or has a space or a backslash. A link never leaves
  your site.
- With a permission, the link shows only for an admin who has it. Without one, it shows for every
  admin who can read the entity. The link is not an action: nothing runs and nothing is audited.
  The target page must check its own permission.
- The list hides the links on the deleted rows.

## Actions

An action is a button that calls your code for one row (`AdminActionScope.Row`: on each row of
the list and on the detail page) or for the selected rows of the list (`AdminActionScope.Bulk`,
at most 100 rows), or both:

```csharp
e.AddAction(new AdminActionDefinition<AdminEntityRef>
{
    Id = "entities.product.retire",           // entities.<key>.<verb>; also the audit action
    Title = "Retire",                         // a key of the AdminKit strings or a text
    Permission = "entities.product.update",   // any registered permission
    Scope = AdminActionScope.RowAndBulk,
    RequiresConfirmation = true,
    RunAsync = static async (context, cancellationToken) =>
    {
        // A scope per run: a Blazor circuit must not keep a context.
        await using var scope = context.Services.CreateAsyncScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShopDbContext>();
        var product = await shop.Products.SingleAsync(p => p.Id == Guid.Parse(context.Target.Id), cancellationToken);
        product.Status = ProductStatus.Retired;
        await shop.SaveChangesAsync(cancellationToken);
        return AdminActionResult.Success(new { status = "Retired" });
    },
});
```

- The target is `AdminEntityRef(EntityKey, Id)`, the ID is the row key as invariant text.
  `EntityKey` on the definition can stay null in `e.AddAction`: it is this entity. A module can
  add an action on the rows of an entity with `IAdminModuleBuilder.AddAction<AdminEntityRef>` and
  `EntityKey` set to a registered entity key; the ID then starts with the module ID.
- For every target the runner checks the permission and `entities.<key>.read` on the database
  path, then finds the row through your query filters, `e.Query` and the soft-delete filter. A row
  that it does not find (another scope, deleted, or an ID from a changed URL) is failed with
  `not_found`, and your `RunAsync` is not called. Your code must still keep its own rules.
- Each target has an `attempted` audit entry and a result entry (`succeeded` or `failed`), with
  target type `entities.<key>` and the row key. A failed target does not stop a bulk run.
- Built-in: with `Delete`, the bulk action `entities.<key>.delete` (permission `delete`,
  confirmation and reason) deletes the selected rows through the same path as the delete on the
  detail page (scope guard, soft delete or your handler's `DeleteAsync`, audit with the row
  title). With a named soft-delete
  filter, the row action `entities.<key>.restore` (see [Delete and soft delete](#delete-and-soft-delete)).
- The list shows the selection column and the bulk bar, and the actions column, only when the
  admin may run an action of that scope.

## CSV export

With `Export` in `e.Operations`, the list has an "Export CSV" button for an admin with
`entities.<key>.export` (sensitive by default: it needs a session with two-factor sign-in).

- The file has the rows of the current search, filters and sort (all pages; the deleted rows
  when "Show deleted" is on) and the list columns. A sensitive member is never in the file.
- A reference column has the display text of the target row, by the same rules as the list: the
  base scope of a registered target entity and its read permission (else the key). AdminKit reads
  the texts in batches of 500 rows through a second context of your `DbContext` type (a second
  connection), because the export query streams on the first one.
- `e.ExportMaxRows` (default 100,000, 1 to 1,000,000): the file ends at the limit. The audit then
  has `"truncated": true`. `e.ExportTimeout` (default 5 minutes, 1 second to 1 hour).
- How it works: the button checks `read` and `export` on the database path and makes a ticket (32
  random bytes) for 60 seconds, bound to the admin and the security stamp of the session, with
  the query. The browser then opens `GET {prefix}/entities/<key>/export?t=<ticket>`. The ticket
  works once, so the URL has no filter value or search text and a link of another page cannot
  start an export. The endpoint checks the permissions again and streams `text/csv; charset=utf-8`
  with a BOM, `Content-Disposition: attachment` and `Cache-Control: no-store`.
- RFC 4180 quoting; a field with a comma, a semicolon, a quote or a line break is in quotes (Excel
  in a locale with `;` as the list separator splits an opened file on `;`). CSV injection: in a
  text cell (text, enum names, JSON text, a computed string, the display text of a reference, the
  header) a `=`, `+`, `-`, `@`, tab, carriage return, null character or the full-width form of
  `=`, `+`, `-` or `@` (U+FF1D, U+FF0B, U+FF0D, U+FF20) at the start of the value, or right after a `,` or `;` in it, gets a `'`
  before it (`x;=1+1` becomes `"x;'=1+1"`).
  Numbers, times, Boolean values, Guids and pairs that AdminKit formats itself are not changed, so
  a negative number keeps its sign. Times are ISO 8601 in UTC (`2026-12-01T09:00:00Z`).
- The audit has one entry `entities.<key>.export` (`attempted`, then `succeeded` or `failed`) with
  `{ "rows": n, "columns": [keys], "filters": [keys] }`: no filter value and no search text.

## Permissions and menu

AdminKit adds one permission for each operation in `e.Operations` (default: `Read` only):

| Permission | Default roles | Sensitive |
|---|---|---|
| `entities.<key>.read` | Admin, Manager | no |
| `entities.<key>.create` | Admin | no |
| `entities.<key>.update` | Admin | no |
| `entities.<key>.delete` | Admin | no |
| `entities.<key>.export` | Admin | yes |

`e.Permission(operation, grantTo, sensitive)` changes the defaults of one operation. The menu
link of the entity is in the group Data. Set `e.MenuGroup` to the ID of a menu group that a module
registers to move it. An unknown group stops the start.

## Start checks

The start stops with one exception that lists every problem: a key that is not valid or is used
two times, an empty display name, no column, a timeout out of range, an unknown menu group, a
context that is not registered, an entity that is not in the model or has no single key, a
member that is not a mapped property, an unsupported type, a filter or search that does not fit
the kind, a computed sort, filter or search that does not translate to SQL, the sensitive
member rules (also `AuditValues()` on a sensitive member), a field rule on the wrong kind,
`Create` without a public parameterless constructor (unless the entity has a handler), `Create`
or `Update` without a writable field, a soft-delete member of another type or an unknown query
filter name, a reference field that is not a foreign key to its target or whose expressions do
not translate to SQL, a handler on an entity without a write operation or without its keyed
registration, `Editable()` without a handler or on a computed field, an export limit or timeout
out of range, and an action with an ID that is not `entities.<key>.<verb>` or an entity key of
another or an unregistered entity. The model checks read `context.Model` only. They make no database query.
