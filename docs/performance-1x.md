# Performance with large data (1.x)

AdminKit was measured on PostgreSQL with large tables. This page has the numbers, the host indexes
that we recommend, and the settings that you can change. The test harness is in
`tests/AdminKit.PerformanceTests`. It is opt-in: the project is built with the solution, but its test
is skipped unless the environment variable `ADMINKIT_PERF=1` is set, so CI and the release run do not
seed the large database.

## Method

- One PostgreSQL 18 container (Testcontainers) on a developer laptop. The database has the host
  `AspNetUsers` table (a user type over ASP.NET Core Identity), a host `Orders` table with one
  entity, and the AdminKit audit table.
- Two sizes: 100 000 users, 50 000 orders and 100 000 audit entries; and ten times more (1 000 000,
  500 000 and 1 000 000).
- The host tables have **no index** except the primary key, as in a typical host. The harness then
  adds the recommended indexes below and measures again.
- Each number is the median of 5 runs, in milliseconds, after one warm-up run. The numbers come
  from one developer laptop and vary by several milliseconds between runs. The widget numbers
  are for a cold widget cache. The dashboard cache (`Dashboard.CacheDuration`) keeps the result, so
  this cost is paid once for each cache period and not for each page view.

Run it yourself (the harness prints the same rows as the table below, with the columns "No host
index" and "Recommended host indexes"):

```bash
ADMINKIT_PERF=1 dotnet test tests/AdminKit.PerformanceTests
ADMINKIT_PERF=1 ADMINKIT_PERF_USERS=1000000 ADMINKIT_PERF_ORDERS=500000 ADMINKIT_PERF_AUDIT=1000000 \
  ADMINKIT_PERF_OUT=perf.md dotnet test tests/AdminKit.PerformanceTests
```

## Results

Milliseconds. Each size is two harness runs. "Before" is the "No host index" column of a run at the
commit before this change (the merge base with `main`), with this harness copied into that commit
(the only other change there is the `InternalsVisibleTo` line for the harness project). "After" is
the "No host index" column of a run at the commit with the change. "Index" is the "Recommended host
indexes" column of the same run as "After".

| Measure | 100k before | 100k after | 100k index | 1M before | 1M after | 1M index |
|---|---:|---:|---:|---:|---:|---:|
| User list, page 1 (exact count) | 6.3 | 9.6 | 7.6 | 32.5 | 58.6 | 52.8 |
| User list, search "user99" | 22.6 | 31.4 | 28.3 | 224.1 | 245.7 | 244.1 |
| User list, page 1 (no count) | 1.0 | 2.0 | 2.4 | 0.9 | 4.1 | 0.7 |
| Dashboard: new users widget | 44.7 | 22.9 | 17.5 | 379.4 | 98.3 | 62.8 |
| Dashboard: active users widget | 11.7 | 11.4 | 8.8 | 150.3 | 46.2 | 43.0 |
| Dashboard: blocked users count | 7.4 | 9.2 | 1.4 | 60.6 | 83.7 | 7.4 |
| Dashboard: unconfirmed email count | 6.3 | 8.4 | 8.2 | 54.0 | 37.0 | 40.0 |
| Dashboard: latest users | 15.6 | 16.5 | 1.3 | 132.8 | 110.7 | 0.7 |
| Dashboard: all user widgets | 87.1 | 70.4 | 29.5 | 1024.1 | 273.3 | 130.2 |
| Entity list, page 1 (exact count) | 2.1 | 2.3 | - | 11.8 | 7.1 | - |
| Entity list, filter status (exact count) | 11.1 | 12.7 | - | 43.8 | 39.8 | - |
| Entity list, search (exact count) | 13.7 | 19.7 | - | 49.5 | 61.0 | - |
| Entity list, filter status (no count) | 0.7 | 1.2 | - | 0.5 | 1.4 | - |
| Entity list, page 1000 (no count) | 1.5 | 1.7 | - | 1.6 | 4.3 | - |
| Audit log, newest page | 0.8 | 2.1 | - | 10.5 | 2.2 | - |
| Audit log, page from the middle | 0.7 | 0.9 | - | 0.5 | 1.6 | - |

Small differences (a few milliseconds) are noise. Only the user rows have an "Index" column, because the recommended indexes are on the host
user table.

## What we found

- **User stats widgets.** The "new users" widget ran nine `COUNT` queries (one for each range),
  and "recently active" ran three. Each query read the whole user table. They now run as one
  conditional aggregate each (`COUNT(*) FILTER (WHERE ...)` on PostgreSQL), so the table is read
  once. The new users widget is 3.9 times faster at one million users (379 ms to 98 ms), the
  active users widget 3.3 times, and all user widgets together 3.7 times (1024 ms to 273 ms). The rest of the cost is the table scan itself; an index removes it.
- **Latest users and blocked count** read the table without an index: 111 ms and 84 ms at one
  million users, 0.7 ms and 7.4 ms with an index. The host decides on these indexes (below).
- **Entity list count.** The exact count costs almost nothing without a filter on a table that the
  database counts quickly (7.1 ms at 500 000 rows), but it grows with the filtered rows: a filter
  or a search takes 40 to 61 ms at 500 000 rows, and the same page without a count takes 1.4 ms. The
  default stays `AdminEntityCount.Exact` in 1.x (see "Settings").
- **Audit log.** It uses keyset paging. A page from the middle of one million entries takes
  1.6 ms, the same as the newest page. No change is needed.
- **User list.** Page 1 is fast. A search that matches inside the text (`contains`) scans the
  table and costs 245 ms at one million users, with or without the count. A host that needs a fast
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
the database reads the table anyway. We tried a partial index for it; the measure did not change, so
the harness and this list have three indexes, not four. It costs one table scan (37 ms at one million users) for each
cache period.

## Settings

| Setting | Effect | Advice |
|---|---|---|
| `Dashboard.CacheDuration` | How long a widget result is kept | Raise it on a large database. The stats are not live numbers. |
| `AdminIdentityUserOptions.CountTotal = false` | The user list has no exact count; it reads one row more than the page | Use it above about one million users. |
| `AdminEntityOptions.Count = AdminEntityCount.None` | The entity list has no count; it shows "Page n" and a next button | Use it for a table above about one million rows, or when a filter or search takes more than 50 ms. |

The default of `AdminEntityOptions.Count` stays `Exact` in 1.x. A change of the default would
change the list page ("Page n of m (k rows)") of every host on update, and the exact count is
cheap for the usual admin tables (7.1 ms at 500 000 rows). The setting is for each entity, so a
host can mix: exact for small tables and no count for the large ones.

## Store authors

`IAdminUserStatsStore` has two new members, `CountCreatedRangesAsync` and `CountActiveRangesAsync`.
They have a default implementation that calls the single-range members one after the other, so a
store that you wrote keeps working. Override them to count all ranges in one query, as
`AdminKit.Identity` does.
