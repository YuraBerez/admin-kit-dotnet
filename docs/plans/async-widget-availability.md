## Implementation plan
**Approach.** `IAdminWidgetAvailability` keeps one member, and it is async. `Dashboard.razor` runs all
checks through it in one scope per load. The user-stats check becomes a registered availability, so the
special case leaves `Dashboard.razor`. We change the existing interface (0.x allows it, ADR-0009) and
list it as Breaking. We add no sync bridge: two members are two mechanisms, and default bodies on both
let a type implement neither and be "always available" without a warning.
**Files.** `src/AdminKit/Dashboard/IAdminWidgetAvailability.cs`, `AdminHealthAvailability.cs`,
`src/AdminKit.StoreBilling/BillingWidgetAvailability.cs` — changed (`ValueTask.FromResult`).
`src/AdminKit/Users/AdminUserStatsAvailability.cs` — new, internal, uses `AdminUserStatsReader` from the
scope. `Modules/AdminModuleSet.cs` — registers it for each widget with `UserStats`. `Shell/Dashboard.razor`
— one async loop, `UserStats` branch removed. `PublicAPI.Shipped.txt` and `Unshipped.txt`, `CHANGELOG.md`
(`### Changed`, "Breaking"), `docs/dashboard.md`.
**Contracts.** Consumers: `Dashboard.razor`, three built-in checks.
```csharp
public interface IAdminWidgetAvailability {
  string WidgetId { get; }
  ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken);
}
```
The token is the disposal token of the page. After 1.0 a new capability uses a default interface method
(with a test of the default) or a new optional interface (ADR-0020), never a new required member.
**Flow.** Per widget: permission first, then each check with that `WidgetId`, in order. A check that
throws logs the error with the widget ID and hides only that widget; other widgets still run. Checks
run one after the other, because one scope is not thread-safe. Each check has a 2 s limit: a linked token (page token + limit) is passed to it, and `Task.WaitAsync(limit, pageToken)` also bounds a check that ignores the token. A fired limit logs the widget ID and hides the widget; a canceled page token ends the load with no log. `Dashboard.razor` owns a disposal CTS, canceled in `Dispose`; `OnInitializedAsync` and the permission callback catch that cancellation; the scope is `CreateAsyncScope`. The scope is disposed with `await using`.

**Migration (hosts with the 0.6.0 interface).** Replace `public bool IsAvailable(IServiceProvider s) => X;`
with `public ValueTask<bool> IsAvailableAsync(IServiceProvider s, CancellationToken ct) =>
ValueTask.FromResult(X);`. The registration does not change. Show it in the CHANGELOG and `docs/dashboard.md`.
**Tests.** `DashboardTests`: async check hides a widget; a throwing check hides only its widget, logs,
and the next widget shows; one scope for all checks, disposed; no check call without permission; canceled
page token, no log; a check that ignores its token is cut at the limit and logged; a check that honors it is canceled at the limit and logged. `SystemHealthWidgetTests` and StoreBilling `WidgetTests`: move to the async member. New
`AdminUserStatsAvailabilityTests`: all parts supported; a missing part hides; `AdminUserStoreException` hides and logs.
**Risks and open questions.** (1) Replace (this plan) or a new interface name with the old one kept?
Keeping both doubles the paths in the dashboard. We recommend replace; the host cost is one line.
(2) The token is in the signature now, so 1.x never needs to add it. OK? (3) Checks run in sequence, so a
slow store check delays the dashboard. We accept it (the doc says "must be fast").
