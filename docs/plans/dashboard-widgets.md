## Implementation plan
Issue #47 (epic #46). Needs ADR-0016 (the widget key and options are hard to reverse; 0015 is the UI kit of #58, which is merged). Builds on `AddDashboardWidget`, `AdminWidgetEntry`, `Dashboard.razor`.

**Approach.** Give each widget a stable string key. The host sets, by key, `Enabled`, `Order`, `Width` and `Parameters` in `AddAdminKit`. `Dashboard.razor` sorts and filters with these values.
A widget loads its own data, so the widget sets the state of the `AdminStateView` (`Loading`, `Empty`, `Error`, `Ready`). `Dashboard.razor` only adds the `AdminSlot` error boundary that it already has for each widget. Per-admin hide/reorder (#49) is a second layer on the same key. Today the key is `<module>.<n>` (position): it breaks when a module changes. A new overload takes an explicit key. The old overload keeps its position key.

**Files.**
- `src/AdminKit.Abstractions/IAdminModuleBuilder.cs`, `src/AdminKit/Modules/AdminModuleBuilder.cs` — changed — new overload, `AdminWidgetDefinition` gets `Key`, `Width`.
- `src/AdminKit/Modules/AdminModuleCatalog.cs` — changed — `AdminWidgetEntry.Id` = key; duplicate or invalid key stops the start.
- `src/AdminKit/Hosting/AdminDashboardOptions.cs` — new — host options; `AdminKitOptions.Dashboard`.
- `src/AdminKit/Shell/Dashboard.razor` — changed — apply options; each widget in `AdminStateView` + error boundary.
- `src/AdminKit/Components/AdminStatTile.razor`, `AdminTrendChart.razor` — new, public (ADR-0010).
- `src/AdminKit/Dashboard/AdminWidgetCache.cs`, `DashboardTimeZone` use — new.
- `docs/dashboard.md` (new; link from README, `docs/modules.md`), `docs/adr/0016-dashboard-widgets.md`, `CHANGELOG.md`, `PublicAPI.Unshipped.txt` (both projects), sample module.

**Contracts.**
- `IAdminModuleBuilder AddDashboardWidget<TComponent>(string key, string title, string permission, int order = 0, AdminWidgetWidth width = AdminWidgetWidth.TwoThirds)`. Key: `^[a-z][a-z0-9_.-]*$`, unique in the module. Full ID is `<module>.<key>`.
- `enum AdminWidgetWidth { Third = 1, TwoThirds = 2, Full = 3 }`: 1, 2 or 3 columns of the 3-column grid (`md`: 4/8/12). Default `TwoThirds`.
- `AdminDashboardOptions`: `string TimeZone` (IANA ID, default `"UTC"`, checked at start); `TimeSpan CacheDuration` (default 2 min, 1 to 5 min); `AdminDashboardOptions Widget(string id, Action<AdminWidgetSettings> configure)`.
- `AdminWidgetSettings`: `bool Enabled = true`, `int? Order`, `AdminWidgetWidth? Width`, `IDictionary<string, object?> Parameters`. Unknown ID stops the start with the list of known IDs. Host call: `o.Dashboard.Widget("users.new", w => w.Enabled = false)`.
- Parameters reach the component as `[Parameter]` values by name, plus the cascading `AdminWidgetContext` (`Id`, `TimeZone`, `Parameters`). A name without a matching `[Parameter]` stops the start.
- `AdminDashboardTimeZone` (scoped service): `TimeZoneInfo Zone`, `DateOnly Today`, `DateTimeOffset StartOfDay(DateOnly)`. Consumer: widgets (#52, #55, #53).
- `AdminWidgetCache.GetOrAddAsync<T>(string widgetId, string key, Func<CancellationToken, Task<T>> load, CancellationToken ct)`: `IMemoryCache`, one load per key at a time, duration from options. A failed load is not cached. Key has no admin data: the query result must not depend on the admin.
- `AdminStatTile` parameters: `string Label`, `decimal? Value`, `decimal? Previous`, `string? Format`, `IReadOnlyList<decimal>? Trend`, `string? PeriodLabel`. Delta = (Value − Previous) / Previous, shown with ▲ or ▼ and the percent. `Previous` of 0 or null shows "—". Number format by the current culture.
- `AdminTrendChart` parameters: `IReadOnlyList<AdminTrendPoint> Points` (`record AdminTrendPoint(DateOnly Date, decimal Value)`), `string Label`, `int Height = 160`. It renders inline SVG with a text alternative; no new dependency (ADR-0008).

**Fit for later issues.** #49 stores hidden and order per admin by full widget ID and applies them after the host options (host `Enabled=false` always wins). #52, #55, #53 register with explicit keys and read `AdminWidgetContext`, `AdminDashboardTimeZone`, `AdminWidgetCache`.

**Tests.**
- Unit: options validation, key rules, order and width, parameter binding (xUnit).
- bUnit: tile delta (up, down, previous 0, null), chart, `Dashboard` with disabled, reordered and failing widget.
- Integration: cache (one load, expiry, failure not cached); start fails on unknown ID.
- Browser style test of `/` at 360 and 1280 px: no horizontal scroll, tile has border or background. It goes into `tests/AdminKit.IntegrationTests` next to `SignIn/ShellFoundationStyleTests.cs` (no new test project).
- Sample module uses `AdminStatTile`.

**Resolved decisions.**
1. `AdminStateView` (#58, merged): `State` is `AdminViewState` (`Ready`, `Loading`, `Empty`, `Error`), with `OnRetry` and `ChildContent` for `Ready`. A widget uses it itself.
2. The new overload adds a member to `IAdminModuleBuilder`: allowed in 0.6.0, listed in the CHANGELOG as breaking for test doubles.
3. The guide tells hosts to use the keyed overload for any widget they configure.
4. The cache is process-local, and the guide says so. `AddAdminKit` registers `IMemoryCache` (`AddMemoryCache`). A key per user type (#52) belongs in the key that the caller builds.
5. `AdminTrendPoint` is a small sealed class, not a record, to keep the public API small.
