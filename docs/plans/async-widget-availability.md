## Implementation plan

**Approach.** `IAdminWidgetAvailability` has one member, and it is async. `Dashboard.razor` runs every
check of every widget through that one member inside one scope per load. The user-stats check
(`AdminUserStatsReader.IsAvailableAsync`) becomes a registered availability, so the special case leaves
`Dashboard.razor`. We change the existing interface (0.x allows it, ADR-0009) and list it as Breaking.
We add no sync bridge: two members would be two mechanisms, and a default body on both would let a type
implement neither and be "always available" without a warning.

**Files.** `src/AdminKit/Dashboard/IAdminWidgetAvailability.cs` changed (member replaced).
`AdminHealthAvailability.cs`, `src/AdminKit.StoreBilling/BillingWidgetAvailability.cs` changed
(`ValueTask.FromResult`). `src/AdminKit/Users/AdminUserStatsAvailability.cs` new (internal).
`src/AdminKit/Modules/AdminModuleSet.cs` changed (registers it for each widget that has `UserStats`).
`src/AdminKit/Shell/Dashboard.razor` changed (one async loop; the `UserStats` branch is removed).
`PublicAPI.Shipped.txt` (remove old line), `PublicAPI.Unshipped.txt`, `CHANGELOG.md`
(`### Changed`, "Breaking:"), `docs/dashboard.md` changed.

**Contracts.**
```csharp
public interface IAdminWidgetAvailability {
  string WidgetId { get; }
  ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken);
}
```
`services` is the one scope of the load. The token is the component's disposal token, so a check stops
when the admin leaves. Consumers: `Dashboard.razor`; the three built-in checks. After 1.0 a new capability
uses a default interface method (with a test of the default) or a new optional interface (ADR-0020);
no new required member. `AdminUserStatsAvailability` resolves `AdminUserStatsReader` from `services`.

**Dashboard flow.** Per widget: permission first, then the checks with `WidgetId` equal, in order. A check
that throws (not `OperationCanceledException` of our token) logs the error with the widget ID and hides
only that widget. The check of another widget still runs. Checks of the same load run one after the
other, because one scope is not thread-safe. The scope is disposed with `await using`.

**Migration (hosts that wrote the 0.6.0 interface).** Replace
`public bool IsAvailable(IServiceProvider s) => X;` with
`public ValueTask<bool> IsAvailableAsync(IServiceProvider s, CancellationToken ct) => ValueTask.FromResult(X);`.
The registration does not change. Show this in the CHANGELOG and `docs/dashboard.md`.

**Tests.** `DashboardTests`: async check hides a widget; a throwing check hides only its widget, logs,
and the next widget still shows; one scope for all checks and it is disposed; a check is not called when
the permission is missing; a canceled token stops the load without a log. `SystemHealthWidgetTests`,
`StoreBilling WidgetTests`: move to the async member. New `AdminUserStatsAvailabilityTests`: all parts
supported, a missing part hides, a failing store (`AdminUserStoreException`) hides and logs. A test
double of the interface as in 0.6.0 is not possible (the build breaks, by design in 0.x).

**Risks and open questions.**
1. Replace (this plan) or a new interface name with the old one kept? Keeping both doubles the paths in
   the dashboard. We recommend replace. The cost is one line for each host check.
2. `CancellationToken` is required in the signature now, so 1.x never needs to add it. OK?
3. A slow store check delays the whole dashboard (checks run in sequence). We accept this, as the doc
   already says a check "must be fast". Add a per-check timeout later with a default method if needed.
