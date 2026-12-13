## Implementation plan

**Approach.** Add optional `IAdminUserStatsStore : IAdminUserStore`, as `IAdminUserBlockStore` is
optional. It is not an `AdminUserCapabilities` flag: stats are read-only and have no permission.
A widget finds it with `store as IAdminUserStatsStore`. The store reports which parts it can
answer in `Supported`, so a widget hides a tile and does not fail. All counts take a half-open UTC
interval `[from, to)`. A caller does the "same elapsed time" comparison with two intervals. The
widgets (#52) own the time zone and the cache; the store gets only UTC instants and a zone.

**Contracts** (`AdminKit.Abstractions`, new files, entries in `PublicAPI.Unshipped.txt`).
```csharp
[Flags] public enum AdminUserStatsParts { None = 0, Created = 1, LastSignIn = 2, Blocked = 4, EmailConfirmation = 8 }
public interface IAdminUserStatsStore : IAdminUserStore {
  AdminUserStatsParts Supported { get; }
  Task<long> CountCreatedAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
  Task<IReadOnlyList<AdminDayCount>> CountCreatedPerDayAsync(DateOnly firstDay, int days, TimeZoneInfo zone, CancellationToken ct);
  Task<long> CountActiveAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct); // last sign-in in [from, to)
  Task<long> CountBlockedAsync(CancellationToken ct);
  Task<long> CountUnconfirmedEmailAsync(CancellationToken ct);
  Task<IReadOnlyList<AdminUserSummary>> LatestCreatedAsync(int count, CancellationToken ct); // newest first, count 1..50
}
public readonly record struct AdminDayCount(DateOnly Day, long Count);
```
A method for a part not in `Supported` throws `NotSupportedException`. `CountTotal` is not used:
"all time" is `CountCreatedAsync(DateTimeOffset.MinValue, to)`. Consumer of all members: #52.

**Identity** (`AdminKit.Identity`, changed). `AdminIdentityUserStore<TUser>` implements the
interface. All queries start from `BaseQuery()` (the type filter applies).
- `Created` is supported when `CreatedAtExpression` is set (already kept in the settings).
  `LastSignIn` needs a new `AdminIdentityTypeSettings.LastSignInAtExpression`, set from
  `options.LastSignInAt` in `AdminIdentitySetup` (the compiled func stays for `FindAsync`). The
  `LastSignInAt` option already exists as an expression, so no new option and no API change there.
- `Blocked` is always supported: reuse `BlockedPredicate` (`LockoutEnabled && LockoutEnd >=
  BlockedFrom`). A timed lockout is not "blocked".
- `EmailConfirmation` is always supported: `Email != null && !EmailConfirmed`.
- Range filter: `from <= member && member < to`, built from the member expression with
  `AdminIdentityExpressions.Parameter`, as `StartsWith` does. A user with a null date is not counted.
- `LatestCreatedAsync`: order by `CreatedAtExpression` descending, `Take(count)`, same mapping as `SearchAsync`.
- Per day: one query projects only the `CreatedAt` values of `[StartOfDay(firstDay), StartOfDay(firstDay+days))`.
  C# buckets them with `TimeZoneInfo.ConvertTime(value, zone)`. This does not use `AT TIME ZONE`,
  `date_trunc` or `strftime`, which differ on PostgreSQL, SQL Server and SQLite. `days` is 1..62
  and the query has a cap (default 100 000 rows, a `CountPerDayRowCap` setting); over the cap
  throws `InvalidOperationException` with a clear text. A day count includes days with 0.
- Start check (`AdminIdentityStartCheck`): none new; a missing expression only lowers `Supported`.

**Files.** `AdminKit.Abstractions/{IAdminUserStatsStore,AdminUserStatsParts,AdminDayCount}.cs` new;
`AdminKit.Identity/{AdminIdentityUserStore,AdminIdentityTypeSettings,AdminIdentitySetup}.cs` changed;
`tests/AdminKit.TestModule/FakeUserStore.cs` gets a fake with stats for #52 tests.

**Data.** None. No migration. Hosts should index the created and last sign-in columns (doc note).

**Tests.** Unit (`tests/AdminKit.Identity.Tests/StatsTests.cs`): the half-open edges (a row at `from`
counts, a row at `to` does not); two adjacent intervals sum to one; null dates; filter applied;
`Supported` for each option mix; per-day buckets in `Europe/Kyiv` across a DST change and in `UTC`;
cap error; latest order and count limits. Run the same suite on PostgreSQL (existing fixture),
SQLite (in-memory) and SQL Server (container, as `AdminKit.SqlServer.IntegrationTests`).
Date comparison on SQLite may not translate for `DateTimeOffset`; if so, the test shows it and the
store compares a UTC ticks conversion for that provider only.

**Docs.** `docs/identity.md` (mapping, blocked and unconfirmed rules, indexes), `docs/dashboard.md`
(the store contract for widget authors), `CHANGELOG.md`.

**Risks and open questions.**
1. Per-day uses C# bucketing with a row cap. A host with a very large 30-day signup count would hit the cap. Accept, or use 30 `COUNT` queries?
2. Stats as a store interface without an `AdminUserCapabilities` flag: OK?
3. `CountActiveAsync` counts "last sign-in" only. A host without `LastSignInAt` gets no activity tiles.
