## Implementation plan

**Approach.** Add optional `IAdminUserStatsStore : IAdminUserStore`, like `IAdminUserBlockStore`.
It is not an `AdminUserCapabilities` flag (read-only, no permission). A widget finds it with
`store as IAdminUserStatsStore`. `Supported` tells which parts the store can answer, so a widget
hides a tile. Counts take a half-open UTC interval `[from, to)`: a caller does "same elapsed time"
with two intervals. Time zone and cache stay in the widgets.

**Contracts** (`AdminKit.Abstractions`; `PublicAPI.Unshipped.txt`). Consumer: widgets (#52).
```csharp
[Flags] enum AdminUserStatsParts { None=0, Created=1, LastSignIn=2, Blocked=4, EmailConfirmation=8 }
readonly record struct AdminDayCount(DateOnly Day, long Count);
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
A method for a part not in `Supported` throws `NotSupportedException`. "All time" is `from = MinValue`.

**Identity** (`AdminKit.Identity`). `AdminIdentityUserStore<TUser>` implements it; queries start
from `BaseQuery()` (type filter applies).
- `Created`: supported when `CreatedAtExpression` is set. `LastSignIn`: new
  `AdminIdentityTypeSettings.LastSignInAtExpression`, set from the existing `options.LastSignInAt`
  expression in `AdminIdentitySetup`; the compiled func stays. No new public option.
- `Blocked` (always): reuse `BlockedPredicate` (`LockoutEnabled && LockoutEnd >= BlockedFrom`); a timed lockout is not blocked.
- `EmailConfirmation` (always): `Email != null && !EmailConfirmed`.
- Range: `from <= member && member < to`, built with `AdminIdentityExpressions.Parameter`. Null dates are not counted.
- Latest: order by `CreatedAtExpression` descending, `Take(count)`, same mapping as `SearchAsync`.
- Per day: one query projects only `CreatedAt` in `[StartOfDay(first), StartOfDay(first+days))`; C#
  buckets with `TimeZoneInfo.ConvertTime`. No `AT TIME ZONE`, `date_trunc` or `strftime` (they
  differ on PostgreSQL, SQL Server, SQLite). `days` 1..62; row cap 100 000, over it throws
  `InvalidOperationException`. Days with 0 are in the result.

**Files.** Abstractions: `IAdminUserStatsStore.cs`, `AdminUserStatsParts.cs`, `AdminDayCount.cs`
(new). Identity: `AdminIdentityUserStore.cs`, `AdminIdentityTypeSettings.cs`, `AdminIdentitySetup.cs`
(changed). `tests/AdminKit.TestModule/FakeUserStore.cs`: stats fake for #52. Docs: `docs/identity.md`,
`docs/dashboard.md`, `CHANGELOG.md`. No migration; docs advise an index on the date columns.

**Tests** (`tests/AdminKit.Identity.Tests/StatsTests.cs`). Edges (row at `from` counts, at `to`
not); adjacent intervals sum; null dates; type filter; `Supported` per option mix; per-day buckets in
`Europe/Kyiv` across DST and in UTC; cap error; latest order and limits. Same suite on PostgreSQL
(existing fixture), SQLite (in-memory) and SQL Server (container). If SQLite cannot translate
`DateTimeOffset` comparison, compare a UTC ticks conversion on that provider only.

**Open questions.** 1) Per-day by C# bucketing with a row cap, or 30 `COUNT` queries? 2) Stats
without an `AdminUserCapabilities` flag: OK? 3) "Active" means last sign-in only; no
`LastSignInAt` mapping means no activity tiles.
