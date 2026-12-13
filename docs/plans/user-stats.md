## Implementation plan
**Approach.** Add optional `IAdminUserStatsStore : IAdminUserStore`, like `IAdminUserBlockStore`.
It is not an `AdminUserCapabilities` flag (read-only, no permission). A widget finds it with
`store as IAdminUserStatsStore`. `Supported` tells which parts the store can answer, so a widget
hides a tile. Counts take a half-open UTC interval `[from, to)`: a caller does "same elapsed time"
with two intervals. Time zone and cache stay in the widgets.
**Contracts** (`AdminKit.Abstractions`; `PublicAPI.Unshipped.txt`). Consumer: widgets (#52).
```csharp
[Flags] enum AdminUserStatsParts { None, Created=1, LastSignIn=2, Blocked=4, EmailConfirmation=8 }
record struct AdminDayCount(DateOnly Day, long Count);
interface IAdminUserStatsStore : IAdminUserStore {
  AdminUserStatsParts Supported { get; }
  Task<long> CountCreatedAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
  Task<IReadOnlyList<AdminDayCount>> CountCreatedPerDayAsync(DateOnly firstDay, int days, TimeZoneInfo zone, CancellationToken ct);
  Task<long> CountActiveAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct); // last sign-in in [from, to)
  Task<long> CountBlockedAsync(CancellationToken ct);
  Task<long> CountUnconfirmedEmailAsync(CancellationToken ct);
  Task<IReadOnlyList<AdminUserSummary>> LatestCreatedAsync(int count, CancellationToken ct); // newest first, 1..50
}
```
An unsupported part throws `NotSupportedException`. "All time" is `from = MinValue`.
**Identity** (`AdminKit.Identity`). `AdminIdentityUserStore<TUser, TKey>` implements it; queries start
from `BaseQuery()` (type filter applies).
- `Created`: needs `CreatedAtExpression`. `LastSignIn`: new `AdminIdentityTypeSettings.LastSignInAtExpression`,
  set from the existing `options.LastSignInAt` in `AdminIdentitySetup`; the compiled func stays. No new public option.
- `Blocked` (always): reuse `BlockedPredicate` (`LockoutEnabled && LockoutEnd >= BlockedFrom`); a timed lockout is not blocked. `EmailConfirmation` (always): `Email != null && !EmailConfirmed`.
- Range: `from <= member && member < to` via `AdminIdentityExpressions.Parameter`; null dates not counted. Latest: `CreatedAtExpression` descending, `Take(count)`, mapping of `SearchAsync`.
- Per day: one query projects only `CreatedAt` in `[StartOfDay(first), StartOfDay(first+days))`; C#
  streams (`AsAsyncEnumerable`) and buckets with `TimeZoneInfo.ConvertTime`; memory is O(days), no row cap. No `AT TIME ZONE`, `date_trunc` or `strftime` (they
  differ on PostgreSQL, SQL Server, SQLite). `days` 1..62. Days with 0 are in the result.
**Files.** New in Abstractions: the three types above. Changed in Identity: `AdminIdentityUserStore`,
`AdminIdentityTypeSettings`, `AdminIdentitySetup`. Also `FakeUserStore.cs` (stats fake), `docs/identity.md`,
`docs/dashboard.md`, `CHANGELOG.md`. No migration; docs advise an index on the date columns.
**Tests** (`tests/AdminKit.Identity.Tests/StatsTests.cs`). Edges (row at `from` counts, at `to`
not); null dates; type filter; `Supported` per option mix; per-day buckets in `Europe/Kyiv` across
DST and in UTC; latest order. Same suite on PostgreSQL (existing fixture), SQLite
(in-memory) and SQL Server (container). SQLite cannot compare `DateTimeOffset` as text (and UTC ticks do not translate either), so the SQLite model maps a value converter; documented in `docs/identity.md`.
**Open questions.** 1) Per-day by streamed C# bucketing, or 30 `COUNT` queries? 2) Stats
without an `AdminUserCapabilities` flag: OK? 3) "Active" means last sign-in only; no
`LastSignInAt` mapping means no activity tiles.
