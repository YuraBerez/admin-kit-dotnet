# 0016. Dashboard widgets: stable keys, host settings, building blocks

- Status: ACCEPTED
- Date: 2026-12-13

## Context

A widget had only an ID of the form `<module>.<n>`, where n is the position of its registration
in the module. A host cannot configure a widget by that ID in a safe way: the ID changes when a
module adds a widget before it. A host could not hide a built-in widget, change the order or the
width, or give a widget a value. A module author had no shared number tile, no chart, no time zone
for "today" and no cache for a slow query. The widget API is public, so the shape of the key and of
the options is hard to change after the first release (ADR-0009).

## Options

1. **Widget ID.**
   a. Keep the position ID.
   b. Add a key that the module author chooses. The ID is `<module>.<key>`.
2. **Host settings.**
   a. Attributes on the component.
   b. A call in `AddAdminKit`: `o.Dashboard.Widget("module.key", w => ...)` with `Enabled`, `Order`,
      `Width` and `Parameters`.
3. **Widget parameters.**
   a. A cascading `AdminWidgetContext` only.
   b. Also normal `[Parameter]` values by name, checked on start.
4. **Cache.**
   a. A cache inside each widget.
   b. One `AdminWidgetCache` over `IMemoryCache`, with one load for each key at a time.
5. **Chart.**
   a. A chart library (a new dependency, ADR-0008).
   b. Inline SVG, with a text alternative.

## Decision

1. Option b. `AddKeyedDashboardWidget<T>(key, title, permission, order, width)`. The key is
   `^[a-z][a-z0-9_.-]*$`, unique in its module. The old method keeps the position ID. The new
   method has its own name, because the analyzer rules RS0026 and RS0027 do not allow another
   overload of `AddDashboardWidget` with more parameters than the one that has an optional
   parameter. `IAdminModuleBuilder` gets a new member: a test double must add it (0.6.0, listed as
   breaking in the changelog).
2. Option b. An unknown widget ID stops the start and lists the known IDs. `Enabled = false` wins
   over everything that comes later, for example a per-admin setting.
3. Option b. A parameter name without a matching public `[Parameter]` property stops the start.
   The widget also gets `AdminWidgetContext` (ID, time zone, parameters).
4. Option b. The cache is in the memory of the process. It has no admin in its key, so a widget
   checks the permission before it calls the cache. A host with many instances runs one query for
   each instance. A failed load is not cached. The time is 1 to 5 minutes.
5. Option b. `AdminStatTile` and `AdminTrendChart` have no MudBlazor type in their API and no
   new dependency. `AdminDashboardTimeZone` gives "today" and the start of a day in the dashboard
   time zone (default UTC).

## Consequences

- A host can hide, order, resize and parameterize a widget with a stable ID. A module author who
  wants this must use the keyed method.
- The public API grows by the options, the settings, the context, the cache, the time zone service,
  two components and one point type.
- A widget loads its own data and sets its own `AdminStateView`; the dashboard only adds the error
  boundary around it.
- The cache is not shared between instances. A shared cache needs a different design.

See [dashboard.md](../dashboard.md) for the usage.
