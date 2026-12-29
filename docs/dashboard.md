# Dashboard

The dashboard is the start page of the admin. It shows the widgets of the modules that the
admin may see. A host decides which widgets show, in which order and how wide. A module author
adds widgets and builds them from the shared tiles. The decision is in
[ADR-0016](adr/0016-dashboard-widgets.md). A sample widget is
`samples/AdminKit.Sample.Module/OpenOrdersWidget.razor`.

## How it works

- Each widget has an ID: `<module id>.<key>`, for example `sample.orders`. A widget that a module
  registered without a key has the ID `<module id>.<n>`, where n is its position in the module. A
  position changes when the module adds a widget before it, so a host must not use it in the
  options.
- A widget shows only when the admin has its permission. Without it AdminKit does not create the
  component.
- Each widget is in its own error boundary. An exception shows a general text in that widget
  only, and goes to the log with the module ID. The other widgets and the page stay.
- The grid has 3 columns on a wide screen and 1 column on a narrow screen. A widget is `Third`
  (1 column), `TwoThirds` (2 columns, the default) or `Full` (3 columns).
- Widgets sort by order (lower first), then by title.

## The layout of one admin

Each admin can change the dashboard for themselves. The **Customize** button opens an edit mode
with a list of the widgets that the admin may see. The buttons next to each widget show or hide it
and move it up or down. **Save** stores the layout, **Cancel** drops the changes and **Reset to
default** deletes the layout of the admin, after a confirm dialog. The decision is in
[ADR-0017](adr/0017-dashboard-admin-layout.md).

- The host options stay the base layer. A widget that the host disabled never shows, and the admin
  layer never adds a widget.
- A widget that the admin hid is dimmed in the edit list, so it can come back. When the admin hid
  every widget, the page says so and has a button to open the edit mode.
- A new widget that the host or a module adds shows last, until the admin moves it.
- When an admin loses the permission of a widget, the widget disappears at once. The stored choice
  stays and applies again when the permission returns.
- The layout is a personal view setting. A change is not written to the audit log. A host has no API
  to read or set it. Rows are in the table `dashboard_layout` and are deleted with the admin.

## Configure the built-in widgets

Set the widgets by ID in `AddAdminKit`:

```csharp
services.AddAdminKit(o =>
{
    o.UsePostgreSql(connectionString);
    o.Dashboard.TimeZone = "Europe/Kyiv";                 // default "UTC"
    o.Dashboard.CacheDuration = TimeSpan.FromMinutes(5);  // 1 to 5 minutes, default 2

    o.Dashboard
        .Widget("example.widget", w => w.Enabled = false)        // hide a widget for every admin ("example.widget" is an example ID; the ID must exist, else the start fails)
        .Widget("sample.orders", w =>
        {
            w.Order = -1;                                         // before the others
            w.Width = AdminWidgetWidth.Full;
            w.Parameters["Days"] = 5;                             // a [Parameter] of the component
        });
});
```

| Setting | What it does |
|---|---|
| `Enabled` | `false` hides the widget for every admin. The component is not created. The default is `true`. |
| `Order` | Replaces the order of the module. |
| `Width` | Replaces the width of the module. |
| `Parameters` | Gives values to the public `[Parameter]` properties of the component, by name (no case). |

AdminKit checks the options when the host starts. These stop the start, with a message that
names the problem:

- a widget ID that no widget has (the message lists the known IDs);
- a time zone that the system does not know (use an IANA ID such as `Europe/Kyiv`);
- a cache time outside 1 to 5 minutes;
- a parameter name without a matching public `[Parameter]` property;
- a width that is not `Third`, `TwoThirds` or `Full`.

`Enabled = false` is final. A later per-admin setting (hide or reorder) works on the widgets that
the host left enabled.

## Built-in widgets

| ID | Permission | Shows |
|---|---|---|
| `system.health` | `system.health` (granted to Admin, sensitive: an MFA session) | The health checks of the host and the AdminKit version. |
| `billing.active`, `billing.activity`, `billing.trials`, `billing.dead-letters` | `billing.read` (Admin, Manager) | The subscriptions of `AdminKit.StoreBilling`: [store-billing.md](store-billing.md#dashboard-widgets). |

Each built-in widget is a keyed widget, so a host configures it with `o.Dashboard.Widget(id, ...)`
like its own widgets, for example `w.Enabled = false` or `w.Width = AdminWidgetWidth.Full`.

### `system.health`

The widget shows each check that `HealthCheckService` runs: its name, its status (`Healthy`,
`Degraded` or `Unhealthy`, as text and not only as a colour), how long it ran, and its description.
The first line shows the worst status and the total time. The AdminKit version is under the list.

- **Hidden without health checks.** A host that did not call `AddHealthChecks` has no
  `HealthCheckService`, so the widget does not show at all. A host with the service and no check
  shows the empty text.
- **Own permission.** Give `system.health` to a role to let its admins see the widget. SuperAdmin
  and Admin have it by default; Manager does not. AdminKit checks the permission again before it
  runs the checks, and before it reads the cache.
- **A slow check does not block the page.** The widget loads after the first render and shows the
  loading bar until the checks end. A check that does not end in 10 seconds gives the error text
  with "Try again". The details of a failure go to the log, never to the page.
- **Cached.** The result stays for `Dashboard.CacheDuration` (default 2 minutes), the same for all
  admins. A refresh of the page does not run the checks again inside that time. An error or a
  timeout is not cached.
- **No exception text.** The widget never shows `HealthReportEntry.Exception`. The description is
  shown as the check gives it (cut at 200 characters), so a check must not put secrets or exception
  messages in its description.
- The text is in `AdminKitStrings` (keys `WidgetSystemHealth`, `HealthStatus*`, `HealthDuration`,
  `HealthError`, `HealthEmpty`), so it follows the request culture like the rest of AdminKit.

```csharp
services.AddHealthChecks().AddNpgSql(connectionString);   // the widget shows when this is registered
services.AddAdminKit(o => o.UsePostgreSql(connectionString));

// Optional: change the widget.
o.Dashboard.Widget("system.health", w => { w.Width = AdminWidgetWidth.Full; w.Order = 100; });
```

## Hide a widget when its data is missing: `IAdminWidgetAvailability`

A module registers an `IAdminWidgetAvailability` (a singleton) to hide one of its widgets when the host
cannot supply the data, for example when a service that the widget needs is not registered. The dashboard
asks it after the permission check, each time it builds the list of widgets. The check is async and gets a
`CancellationToken`, so it may await a store. It gets one scope for the whole load, so a scoped service is
built once. The checks run one after the other, because one scope is not safe for parallel use.

- **Time limit.** Each check has 2 seconds. When the limit ends, the dashboard cancels the token, stops
  waiting for the check (also when the check ignores the token), hides the widget and logs an error with the
  widget ID. A check must honor its token. A check that ignores it keeps running in the background until it ends.
- **Failure.** A check that throws hides the widget and the dashboard logs the error with the widget ID. The
  other widgets still show.
- **Page closed.** When the admin leaves the page, the token is canceled and the load ends. This is not logged.

`system.health` and the user widgets use the same mechanism:

```csharp
builder.Services.AddSingleton<IAdminWidgetAvailability>(new MyAvailability("orders.open-orders"));

internal sealed class MyAvailability(string widgetId) : IAdminWidgetAvailability
{
    public string WidgetId => widgetId;                                     // <module id>.<key>
    public ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        ValueTask.FromResult(services.GetService<OrderService>() is not null);
}
```

**Migrate from 0.6.0.** The interface had `bool IsAvailable(IServiceProvider services)`. Replace it with
`public ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken) => ValueTask.FromResult(<the same expression>);`.
The registration does not change.

A widget with no availability is always shown. AdminKit registers one for `system.health` (hidden without `HealthCheckService`) and one for each user widget (hidden when the store lacks a stats part). A hidden widget is not created.

### User widgets

Each user type whose store implements [`IAdminUserStatsStore`](#count-users-iadminuserstatsstore)
(the Identity store does) gets five widgets in the built-in module `users`. A widget shows for an
admin who has `users.<type>.read`. The ID is `users.<type>.<kind>`, for example
`users.customer.new`. The title has the display name of the type. A host changes order, width and
visibility with `o.Dashboard.Widget(id, ...)`. A user type whose store has no stats capability has
no widget.

| Kind | Width | Shows | Needs part |
|---|---|---|---|
| `new` | TwoThirds | Today so far, last 7 days, last 30 days, all time, and a 30-day chart | `Created` |
| `active` | Third | Last sign-in in the last 24 hours, 7 days and 30 days, and stickiness | `LastSignIn` |
| `blocked` | Third | The number of blocked users | `Blocked` |
| `unconfirmed` | Third | The number of users with an unconfirmed e-mail | `EmailConfirmation` |
| `latest` | TwoThirds | The newest 5 users, each a link to the user card | `Created` |

A widget whose part is not in `Supported` does not show (its tiles need that part). A store that
throws when the dashboard asks for `Supported` also hides its widgets, and the failure goes to the log.

Rules of the numbers:

- A day starts and ends in `Dashboard.TimeZone` (default UTC).
- "Today" counts from the start of today to now. It is compared with yesterday, with the same
  weekday last week and with the same day last month, each up to the same elapsed time of its day.
  Elapsed time is real time, so on a day with a clock change the range is 23 or 25 hours long at
  most. The same day last month is the same date, and a short month uses its last day (31 March
  compares with 28 February).
- "Last 7 days" and "last 30 days" are the last complete days (today is not in them). Each is
  compared with the days of the same length just before it. "All time" has no comparison.
- A change shows a dash when the earlier value is 0. It never shows infinity.
- "Recently active" is a snapshot of the last sign-in time of each user. It has no history: it
  cannot show who was active on an earlier day. The windows are 24 hours, 7 days and 30 days back
  from now. Stickiness is the users active in 24 hours divided by the users active in 30 days. It is
  a dash when nobody was active in 30 days.
- "Blocked" does not count a timed lockout after failed sign-ins. This is the same rule as the user
  list filter.
- Every number is cached for `Dashboard.CacheDuration`, in `AdminWidgetCache`, by widget ID and user
  type. The read permission is checked before the cache, so a cached number never goes to an admin
  without it.

To remove one widget, set `Enabled = false` for its ID:

```csharp
o.Dashboard.Widget("users.customer.latest", w => w.Enabled = false);
```

## Add your own widget

1. Write a component. It is not routable (no `@page`).
2. Register it in your module with `AddKeyedDashboardWidget`:

```csharp
builder
    .AddPermission("orders.read", "Read the orders", AdminBuiltInRoles.Admin)
    .AddKeyedDashboardWidget<OpenOrdersWidget>(
        key: "open-orders",          // ^[a-z][a-z0-9_.-]*$, unique in the module
        title: "WidgetOpenOrders",   // a key of your module strings, or a plain text
        permission: "orders.read",   // a registered permission, of any module
        order: 10,
        width: AdminWidgetWidth.TwoThirds);
```

Use `AddKeyedDashboardWidget` for every widget that a host can configure. The older
`AddDashboardWidget(title, permission, order)` still works, but its widget ID is a position. It
has no width, so it is `TwoThirds`.

### Load the data

Load after the first render and show a state until the data comes, so a slow widget does not block
the page. The widget sets its own `AdminStateView`:

```razor
@inject OrderService Orders

<AdminStateView State="_state" ErrorText="The orders could not be loaded." OnRetry="LoadAsync">
  <AdminStatTile Label="Open orders" Value="_open" Previous="_lastWeek" PeriodLabel="vs last week" />
</AdminStateView>

@code {
    private AdminViewState _state = AdminViewState.Loading;
    private decimal _open, _lastWeek;

    [Parameter] public int Days { get; set; } = 7;   // a host can set it with Widget(...).Parameters["Days"]

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender) { await LoadAsync(); }
    }

    private async Task LoadAsync() { /* set _state to Ready, Empty or Error, then StateHasChanged() */ }
}
```

Your service must call `IAdminAuthorization.EnsurePermissionAsync` itself (see
[modules.md](modules.md), rule 8). Throw nothing for an expected error: set `Error` and show a
fixed text. An exception that you do not catch shows the general error text of the widget and
goes to the log. Do not put exception text in `ErrorText`.

### Know your place: `AdminWidgetContext`

The dashboard cascades an `AdminWidgetContext` to each widget:

```csharp
[CascadingParameter] public AdminWidgetContext? Context { get; set; }
// Context.Id, Context.TimeZone (TimeZoneInfo), Context.Parameters (what the host set)
```

It is null when the component runs on a page of its own.

### Days, weeks and months: `AdminDashboardTimeZone`

Inject the scoped `AdminDashboardTimeZone` for every date calculation, so all widgets agree on
"today":

```csharp
@inject AdminDashboardTimeZone Zone
var today = Zone.Today;                                  // DateOnly in the dashboard zone
var from = Zone.StartOfDay(today.AddDays(-6));           // DateTimeOffset, first instant of the day
```

### Count users: `IAdminUserStatsStore`

A user store can also implement `IAdminUserStatsStore` (optional, read only). The Identity store
of `AdminKit.Identity` does ([identity.md](identity.md#counts-for-dashboard-widgets)). Get it from
the keyed store and read `Supported` first, so the widget hides a tile that the store cannot answer:

```csharp
var store = Services.GetRequiredKeyedService<IAdminUserStore>("customer") as IAdminUserStatsStore;
if (store is { Supported: var parts } && parts.HasFlag(AdminUserStatsParts.Created))
{
    var week = await store.CountCreatedAsync(Zone.StartOfDay(today.AddDays(-6)), Zone.StartOfDay(today.AddDays(1)), ct);
    var days = await store.CountCreatedPerDayAsync(today.AddDays(-29), 30, Zone.Zone, ct); // sparkline
}
```

- Counts take a half-open range `[since, before)`. For "same elapsed time" compare two ranges of
  the same length. "All time" is `since = DateTimeOffset.MinValue`.
- `CountActiveAsync` counts the last sign-in in the range. It needs the `LastSignIn` part.
- `CountBlockedAsync` counts blocked users only. A timed lockout after failed sign-ins is not
  blocked, so the tile matches the user list filter.
- `LatestCreatedAsync(1..50)` returns the newest users as list rows.
- The time zone and the cache stay in the widget (`AdminDashboardTimeZone`, `AdminWidgetCache`).

### Cache a slow query: `AdminWidgetCache`

```csharp
var rows = await Cache.GetOrAddAsync(context.Id, $"per-day:{userType}", ct => Orders.PerDayAsync(userType, ct), cancellationToken);
```

- It keeps the result for `Dashboard.CacheDuration` (1 to 5 minutes). Callers with the same key
  wait for one load. A load that throws is not cached.
- The cache key is the widget ID plus your key, so two widgets never share a result. The key has no admin in it, so the result must not depend on the admin. Check the permission
  **before** you call the cache. Put everything else that changes the result in the key: a user
  type, a period, a tenant.
- The cache is in the memory of the process by default. A host with many instances runs the query
  once for each instance. `AddAdminKit` registers `IMemoryCache` with `AddMemoryCache`; the cache
  shares it with the host and uses the key prefix `adminkit.widget:`.
- To share the results between instances, set `o.Cache.UseDistributedCache = true` and
  `o.Cache.KeyPrefix = "example-admin:"` and register an `IDistributedCache`. The result is then
  stored as JSON, so its type must be serializable by System.Text.Json. See
  [Caches](architecture.md#caches).
- **JSON contract for a result type.** The type must read back equal: use records or classes with
  simple members (numbers, strings, `bool`, `DateTimeOffset`, `DateOnly`, `TimeSpan`, enums, lists and
  dictionaries of these, and nested records). Do not use `object` or polymorphic members: they come back
  as `JsonElement`, not as the original value. A type that does not serialize or does not read back is
  logged once as a warning, and AdminKit then keeps that type in the memory of each instance (one extra
  load, no repeated warnings).
- **The values are plain JSON in the shared store.** Nothing is encrypted by AdminKit. Whoever can read
  the host's Redis can read the cached results, so protect the store like the database: network access,
  authentication, TLS. A distributed read that takes longer than 250 ms counts as a miss, so a slow
  store does not slow a page.
- **Personal data stays out of it.** The built-in "latest users" widget has email and display name in its
  rows, so it is always kept in the memory of the instance, also with `UseDistributedCache`. Its
  rows never go to the shared store. Do the same for a widget of your own that holds personal data:
  do not put it in `AdminWidgetCache` with the distributed cache on, or put only counts in it.
- **The permission contract now spans all instances.** Check the permission **before** the cache, and
  keep the admin out of the key. With the shared store one instance's result is served to an admin on any
  other instance, so a result that depends on the admin, or a cache read before the permission check,
  would leak across instances.

## Use the tiles

### `AdminStatTile`

```razor
<AdminStatTile Label="New users" Value="120" Previous="100" Format="#,##0"
               Trend="@(new decimal[] { 3, 5, 4, 8, 7 })" PeriodLabel="vs last week" />
```

| Parameter | Meaning |
|---|---|
| `Label` | What the number is. |
| `Value` | The number. `null` shows a dash. |
| `Previous` | The number of the earlier period. |
| `Format` | A .NET number format. The default is `#,##0.##`. The current culture formats it. |
| `Trend` | Values for a small line under the number, oldest first. It shows with 2 or more values. |
| `PeriodLabel` | The text after the change. You translate it. |

The change is `(Value - Previous) / |Previous|`. A rise shows `▲` and a fall shows `▼`, with the
percent. `Previous` of 0 or `null` shows a dash instead of a change, never infinity. The change
has a text for assistive technology ("Up 20%"); the arrow and the sparkline are hidden from it.

### `AdminStatChange`

```razor
<AdminStatChange Value="@_today" Previous="@_sameWeekday" />
```

The change alone, with the same rule and the same text for assistive technology as the tile. Use it in a
list of comparisons. `Value` and `Previous` are `decimal?`. A dash shows when `Previous` is 0 or `null`.

### `AdminTrendChart`

```razor
<AdminTrendChart Label="New users per day" Points="_points" Height="160" />
```

`Points` is a list of `AdminTrendPoint(DateOnly date, decimal value)`, oldest first. The chart is
inline SVG that is as wide as its parent. It shows the first and last date and the lowest and
highest value under the line, and it has a text alternative (`aria-label`) with the same facts.
Without a point it shows the empty text. It has no chart library and no script.

Both components use the colours of the admin theme, so they follow the brand colour and the dark
mode.

## Test a widget

A widget is a Razor component, so test it with bUnit. Cascade an `AdminWidgetContext`
(`new AdminWidgetContext("sample.orders", TimeZoneInfo.Utc, new Dictionary<string, object?>())`),
register `AdminDashboardTimeZone` and `AdminWidgetCache` (with a `MemoryCache`), and replace your
service with a fake. A host that implements `IAdminModuleBuilder` in a test double must implement
`AddKeyedDashboardWidget` since 0.6.0.
