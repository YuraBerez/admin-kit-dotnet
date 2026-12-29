# Performance with large data (1.x)

AdminKit was measured on PostgreSQL with large tables. This page has the numbers, the host indexes
that we recommend, and the settings that you can change. The test harness is in
`tests/AdminKit.PerformanceTests`. It is opt-in: `scripts/check.sh` and CI do not run it.

## Method

- One PostgreSQL 18 container (Testcontainers) on a developer laptop. The database has the host
  `AspNetUsers` table (a user type over ASP.NET Core Identity), a host `Orders` table with one
  entity, and the AdminKit audit table.
- Two sizes: 100 000 users, 50 000 orders and 100 000 audit entries; and ten times more (1 000 000,
  500 000 and 1 000 000).
- The host tables have **no index** except the primary key, as in a typical host. The harness then
  adds the recommended indexes below and measures again.
- Each number is the median of 5 runs, in milliseconds, after one warm-up run. The widget numbers
  are for a cold widget cache. The dashboard cache (`Dashboard.CacheDuration`) keeps the result, so
  this cost is paid once for each cache period and not for each page view.

Run it yourself:

```bash
dotnet test tests/AdminKit.PerformanceTests
ADMINKIT_PERF_USERS=1000000 ADMINKIT_PERF_ORDERS=500000 ADMINKIT_PERF_AUDIT=1000000 \
  ADMINKIT_PERF_OUT=perf.md dotnet test tests/AdminKit.PerformanceTests
```

## Results

Milliseconds. "Before" is AdminKit 1.x without this change. "After" has the one-pass range counts.
"Index" is "After" with the recommended host indexes.

| Measure | 100k before | 100k after | 100k index | 1M before | 1M after | 1M index |
|---|---:|---:|---:|---:|---:|---:|
| Dashboard: new users widget | 43.6 | 16.6 | 17.5 | 232.8 | 64.8 | 54.3 |
| Dashboard: active users widget | 12.6 | 6.3 | 6.1 | 71.3 | 32.4 | 26.9 |
| Dashboard: blocked users count | 7.5 | 7.7 | 0.8 | 35.2 | 38.5 | 4.5 |
| Dashboard: unconfirmed email count | 6.7 | 6.7 | 3.2 | 31.8 | 33.9 | 32.1 |
| Dashboard: latest users | 15.5 | 14.3 | 0.8 | 81.8 | 85.1 | 0.8 |
| Dashboard: all user widgets | 137.8 | 50.2 | 29.3 | 420.5 | 238.6 | 158.0 |
| User list, page 1 (exact count) | 6.9 | 8.1 | 4.3 | 25.1 | 29.6 | 18.4 |
| User list, page 1 (no count) | 1.0 | 1.0 | 1.4 | 0.8 | 1.0 | 0.9 |
| User list, search "user99" | 36.4 | 22.6 | 22.4 | 226.3 | 226.3 | 218.6 |
| Entity list, page 1 (exact count) | 4.6 | 3.0 | - | 7.8 | 7.7 | - |
| Entity list, filter status (exact count) | 12.8 | 13.9 | - | 40.3 | 41.8 | - |
| Entity list, search (exact count) | 17.7 | 17.8 | - | 49.0 | 49.4 | - |
| Entity list, filter status (no count) | 0.9 | 0.8 | - | 0.4 | 0.4 | - |
| Entity list, page 1000 (no count) | 1.8 | 2.2 | - | 1.3 | 1.3 | - |
| Audit log, newest page | 0.9 | 0.9 | - | 0.5 | 0.5 | - |
| Audit log, page from the middle | 1.8 | 0.8 | - | 0.5 | 0.5 | - |

Small differences (a few milliseconds) are noise. Only the user rows have an "Index" column, because the recommended indexes are on the host
user table.

## What we found

- **User stats widgets.** The "new users" widget ran nine `COUNT` queries (one for each range),
  and "recently active" ran three. Each query read the whole user table. They now run as one
  conditional aggregate each (`COUNT(*) FILTER (WHERE ...)` on PostgreSQL), so the table is read
  once. The new users widget is 3.6 times faster at one million users (233 ms to 65 ms), the
  active users widget 2.2 times. The rest of the cost is the table scan itself; an index removes it.
- **Latest users and blocked count** read the table without an index: 82 ms and 35 ms at one
  million users, 0.8 ms and 4.5 ms with an index. The host decides on these indexes (below).
- **Entity list count.** The exact count costs almost nothing without a filter on a table that the
  database counts quickly (7.7 ms at 500 000 rows), but it grows with the filtered rows: a filter
  or a search takes 40 to 50 ms at 500 000 rows, and the same page without a count takes 0.4 ms. The
  default stays `AdminEntityCount.Exact` in 1.x (see "Settings").
- **Audit log.** It uses keyset paging. A page from the middle of one million entries takes
  0.5 ms, the same as the newest page. No change is needed.
- **User list.** Page 1 is fast. A search that matches inside the text (`contains`) scans the
  table and costs 226 ms at one million users, with or without the count. A host that needs a fast
  search on a large table should keep the search to the start of the text (an index on
  `NormalizedUserName` and `NormalizedEmail` serves it).

## Recommended host indexes

AdminKit never creates an index on a host table: the table and its migrations belong to the host.
For a user table with more than about 100 000 rows, add these (PostgreSQL syntax; names and
quoting follow your own mapping):

```sql
-- "New users" tiles, the sparkline and "Latest users" (CreatedAt is the column that you map in options.CreatedAt).
CREATE INDEX ix_users_created_at ON "AspNetUsers" ("CreatedAt");
-- "Recently active" tiles (the column that you map in options.LastSignInAt).
CREATE INDEX ix_users_last_sign_in_at ON "AspNetUsers" ("LastSignInAt");
-- "Blocked" tile and the "blocked" filter of the user list: a block is a LockoutEnd in year 9999.
CREATE INDEX ix_users_lockout_end ON "AspNetUsers" ("LockoutEnd") WHERE "LockoutEnd" IS NOT NULL;
```

In EF Core: `builder.Entity<AppUser>().HasIndex(u => u.CreatedAt);` and the same for the other
columns (`HasFilter` for the partial index). A multi-type host that shares one table between user
types can put the type column first: `(Kind, CreatedAt)`.

There is no useful index for the "unconfirmed email" count: about a third of the users match, so
the database reads the table anyway. It costs one table scan (32 ms at one million users) for each
cache period.

## Settings

| Setting | Effect | Advice |
|---|---|---|
| `Dashboard.CacheDuration` | How long a widget result is kept | Raise it on a large database. The stats are not live numbers. |
| `AdminIdentityUserOptions.CountTotal = false` | The user list has no exact count; it reads one row more than the page | Use it above about one million users. |
| `AdminEntityOptions.Count = AdminEntityCount.None` | The entity list has no count; it shows "Page n" and a next button | Use it for a table above about one million rows, or when a filter or search takes more than 50 ms. |

The default of `AdminEntityOptions.Count` stays `Exact` in 1.x. A change of the default would
change the list page ("Page n of m (k rows)") of every host on update, and the exact count is
cheap for the usual admin tables (7.7 ms at 500 000 rows). The setting is for each entity, so a
host can mix: exact for small tables and no count for the large ones.

## Store authors

`IAdminUserStatsStore` has two new members, `CountCreatedRangesAsync` and `CountActiveRangesAsync`.
They have a default implementation that calls the single-range members one after the other, so a
store that you wrote keeps working. Override them to count all ranges in one query, as
`AdminKit.Identity` does.
