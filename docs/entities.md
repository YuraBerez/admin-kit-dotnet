# Host entities

AdminKit can show the entities of your own EF Core `DbContext` in the admin: a list with search,
filters, sort and paging, and a detail page. You register each entity in code. AdminKit adds no
table and no migration for it. Decision: [ADR-0011](adr/0011-entity-crud-host-dbcontext.md).
Plan: [plans/entity-crud.md](plans/entity-crud.md).

Status (0.4, in progress): reads (list and detail page) are available. Create, update, delete,
row and bulk actions, CSV export and the write handler come in the next pull requests of #14.

## Register an entity

Chain `AddEntity` on the `AddAdminKit(...)` call. The first type argument is your context, the
second is the entity type.

```csharp
builder.Services.AddDbContext<ShopDbContext>(o => o.UseNpgsql(connectionString));

builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString))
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
| `int`, `long`, `short`, `byte`, `decimal`, `double`, `float` | invariant number | exact (default), range |
| `bool` | Yes or No | exact |
| `enum` | the name, through your strings | exact (a select with the names) |
| `DateTime`, `DateTimeOffset` | `yyyy-MM-dd HH:mm`, UTC | range |
| `DateOnly`, `TimeOnly` | `yyyy-MM-dd`, `HH:mm` | range |
| `Guid` | text | exact |
| `string` mapped to `json` or `jsonb`, `JsonDocument`, `JsonElement` | `{…}` (detail page: the JSON) | none |
| `AdminLatLng` (computed) | `lat, lng` with six decimals | none |

Another type (an array, `byte[]`, a range type) stops the start. Use a computed value for it.
AdminKit references no spatial library: map a PostGIS point with a computed `AdminLatLng` field.

A `DateTime` filter value is UTC. For a `timestamp without time zone` column, AdminKit sends it
without a kind. A date without a time is the start of the day; as the upper limit of a range, it
is the end of the day.

### The list

- **Search**: the columns with `.Search()` (text only), case-insensitive, joined with OR. The
  characters `%`, `_` and `\` in the search text have no special meaning.
- **Filters**: `.Filter()` or `.Filter(AdminFilterKind.Range)`.
- **Sort**: `.Sort()` lets the admin sort by the column. `.DefaultSort(descending)` sorts when
  the admin chose no sort. The key is always the last sort, so the order is stable.
- **Paging**: 25, 50 or 100 rows. `e.Count = AdminEntityCount.Exact` (default) counts the rows.
  For a large table, set `AdminEntityCount.None`: the list then shows only "Page n" and a next
  button.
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
- If you register the member two times, mark both registrations, or use `e.Sensitive(...)`.

### Children

`e.Children(p => p.Variants, c => ...)` shows a read-only table on the detail page, ordered by the
child key, at most 200 rows. The navigation must be a collection navigation of the entity. An owned
collection (`OwnsMany`) is ordered by its key too: the owner key and the ordinal that EF Core adds.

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
the kind, a computed sort, filter or search that does not translate to SQL, and the sensitive
member rules. The model checks read `context.Model` only. They make no database query.
