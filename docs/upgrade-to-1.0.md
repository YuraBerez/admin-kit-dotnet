# Upgrade from 0.x to 1.x

This guide moves a host from any 0.x version (0.1.0 to 0.6.0) to AdminKit 1.1.0. Each breaking
change has two parts: what changed, and the exact edit that your host makes.

You can go straight to 1.1.0. You do not need to install each 0.x version in turn. Do the steps
for every version after the one that you run now.

1.0.0 is the first stable release. From 1.0.0 a minor or patch version only adds, and a breaking
change needs a new major version ([ADR-0020](adr/0020-1x-compatibility-policy.md)). So this is
the last upgrade that can break your code.

## Before you start

1. Back up the admin database. Migrations only go forward. There is no down migration.
2. Read the version table in [Breaking changes by version](#breaking-changes-by-version) and find
   the row for your version. Check each item after it.
3. Use the same version for all AdminKit packages (`AdminKit`, the database package, and any
   `AdminKit.Identity`, `AdminKit.StoreBilling`, `AdminKit.Files`, `AdminKit.FeatureFlags`).

## Steps

1. Update every AdminKit package to 1.1.0:

   ```bash
   dotnet add package AdminKit --version 1.1.0
   dotnet add package AdminKit.PostgreSql --version 1.1.0   # your database package
   ```

   A host that runs 0.4 or older on PostgreSQL adds the package `AdminKit.PostgreSql` (see
   [0.5.0](#050-the-database-driver-moves-to-its-own-package)).
2. Make the edits in [Breaking changes by version](#breaking-changes-by-version) for your
   version. Build. The compiler finds the code breaks. The start checks find the ID breaks.
3. If you use `AdminKit.StoreBilling`, upgrade StoreBilling first
   ([StoreBilling 1.1](#storebilling-11)).
4. Apply the migrations: `dotnet MyApp.dll admin-kit migrate`, or `ApplyMigrationsOnStart`. See
   [Migrations](#migrations).
5. Start the host. Sign in. Open the dashboard, the user list and the audit log.
6. If the host grants the runtime role by hand, grant the new tables. `admin-kit migrate
   --grant-to <runtime-user>` does it for you.

## Breaking changes by version

| You run | Items to check |
|---|---|
| 0.1.x | [0.2.0](#020-mapusertype-needs-a-registered-user-type), then all rows below |
| 0.2.x to 0.4.x | [0.5.0](#050-the-database-driver-moves-to-its-own-package), then all rows below |
| 0.5.x | [0.6.0](#060), then [1.0.0](#100) |
| 0.6.0 | [1.0.0](#100) |

### 0.2.0: `MapUserType` needs a registered user type

**What changed.** In `AdminKit.StoreBilling`, `MapUserType("customer")` now fails the start when
no user type `customer` is registered.

**Your edit.** Register the user type with `AddUserStore` before you map it:

```csharp
builder.Services.AddAdminKit(/* options */)
    .AddUserStore<CustomerStore>("customer", t => t.DisplayName = "Customers")
    .AddStoreBilling(b => b.MapUserType("customer"));
```

### 0.5.0: the database driver moves to its own package

**What changed.** `AdminKit` no longer has a database driver. `UseNpgsql` moves to the new package
`AdminKit.PostgreSql`. It keeps its signature and its namespace
(`Microsoft.Extensions.DependencyInjection`). SQL Server and SQLite have their own packages
(`AdminKit.SqlServer`, `AdminKit.Sqlite`).

**Your edit.**

1. Add the package for your database, with the same version as `AdminKit`.
2. Build. `o.UseNpgsql(connectionString)` compiles without a change.
3. Compile again any library that you built against 0.4 and that calls `UseNpgsql`.

The move changes no migration ID, no history table and no schema.

### 0.6.0

0.6.0 has four breaking items.

**A new member on `IAdminModuleBuilder`.** The interface has a new member,
`AddKeyedDashboardWidget`. AdminKit is the only implementation in the packages, so only a test
double breaks. Your edit: add the member to the class that implements the interface:

```csharp
public IAdminModuleBuilder AddKeyedDashboardWidget<TComponent>(
    string key, string title, string permission, int order = 0, AdminWidgetWidth width = AdminWidgetWidth.TwoThirds)
    where TComponent : Microsoft.AspNetCore.Components.IComponent => this;
```

(In 1.x a public interface gets a new member only with a default body, so this cannot happen
again.)

**The module ID `system` is reserved.** A host module with the ID `system` stops the start. Your
edit: rename the module. See [Reserved IDs](#100-reserved-ids) for what else to rename.

**`AdminKit.StoreBilling` needs `StoreBilling.Entitlements` 1.1.0 or later.** The range is
`[1.1.0, 2.0.0)`. See [StoreBilling 1.1](#storebilling-11).

**SQLite: a value converter for the user widgets.** The user widgets read the date columns
`CreatedAt`, `LastSignInAt` and `LockoutEnd` of your Identity users. On SQLite they need a
`DateTimeOffset` value converter. The converter changes the column type from TEXT to INTEGER. Your
edit, in order:

1. Convert the existing rows first (a migration of your own, or a table rebuild). This includes the
   Identity column `LockoutEnd`.
2. Add the converter in `OnModelCreating`, for example `DateTimeOffsetToBinaryConverter`.
3. Store every `DateTimeOffset` in UTC.

Details and an example: [identity.md](identity.md). A host that has no SQLite Identity users does
not need this.

### 1.0.0

1.0.0 has two items that stop the build or the start, and two items that change what a host or a
user sees.

#### 1.0.0: reserved IDs

**What changed.** The reserved list is now fixed. A host module ID or menu group ID that is
`adminkit`, or starts with `adminkit_`, stops the start. The IDs `files`, `flags` and `billing`
belong to the optional packages `AdminKit.Files`, `AdminKit.FeatureFlags` and
`AdminKit.StoreBilling`. A host module with one of them stops the start with a message that names
the package. The built-in IDs `roles`, `admins`, `settings`, `audit`, `users`, `entities`,
`system`, `admin`, `auth`, `setup`, `login`, `logout`, `invite`, `profile` and `dashboard` were
reserved before or keep working as built-in IDs.

**Your edit.** If the start fails with a reserved ID message, rename the module. Also rename
everything that starts with the old ID:

- the permissions (`files.read` becomes `my_files.read`),
- the menu groups,
- the routes,
- the widget IDs (`<module>.<key>`).

Permission names are stored in roles, so move the stored names too: check the role pages after
the first start. Guide: [Reserved IDs](modules.md#reserved-ids).

#### 1.0.0: `IAdminWidgetAvailability` is async

**What changed.** `bool IsAvailable(IServiceProvider)` becomes
`ValueTask<bool> IsAvailableAsync(IServiceProvider, CancellationToken)`. Each check has a time
limit of 2 seconds. After it the dashboard hides the widget and logs an error.

**Your edit.** One line. Before:

```csharp
public bool IsAvailable(IServiceProvider services) => services.GetService<OrderService>() is not null;
```

After:

```csharp
public ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken) =>
    ValueTask.FromResult(services.GetService<OrderService>() is not null);
```

The registration does not change. A check that awaits something must pass `cancellationToken` on.
Details: [dashboard.md](dashboard.md#hide-a-widget-when-its-data-is-missing-iadminwidgetavailability).

#### 1.0.0: entity references appear by themselves

**What changed.** A one-column foreign key of a registered entity to another registered entity of
the same context now gets a reference without a `.Reference<T>` call, when the target has a
`Title`. The list and the detail page show the title of the target row instead of the key. The
form has a picker.

**Your edit.** None, unless you want the old list. To keep the plain key, turn the reference off
for the field:

```csharp
e.Field(o => o.CustomerId).NoReference();
```

Composite and shadow foreign keys, owned types, and targets that are not registered or have no
title are skipped. They stay as they were.

#### 1.0.0: user list and audit log URLs

**What changed.**

- The user list no longer reads `sort`, `dir`, `page` and `size` from the URL. The table holds
  them. The status and the Boolean and Choice filters stay in the URL.
- The audit log no longer reads `size`, `before` or `after`. The filters and `entry` stay in the
  URL.
- The audit `from` and `to` filters now read and show the admin time zone
  (`o.Dashboard.TimeZone`). They were UTC.
- Dates on both pages use the format `yyyy-MM-dd HH:mm`, with no seconds and no `UTC` suffix. The
  exact UTC time is a tooltip in the audit log.

**Your edit.** If you keep bookmarks, links in a runbook, or a script that opens these pages with
the removed parameters, remove them. An old audit URL with `from` or `to` that has a time of day
shifts by the offset of the zone. Set `o.Dashboard.TimeZone` if your admins work in a zone other
than UTC.

#### 1.0.0: nothing else changes the API

The other 1.0.0 additions are new: the entity picker and link (`AdminEntityPicker`,
`AdminEntityLink`, see [ui-kit.md](ui-kit.md)) and the data kit on the user and audit pages. They
need no edit.

### 1.1.0

No breaking change. 1.1.0 adds the optional package `AdminKit.Quiz` and its tables. See
[Migrations](#migrations).

## Migrations

The migrations only add. The names are the same for each database package. A table is created only
when the version that adds it runs `admin-kit migrate`.

| Version | Migration | What it adds |
|---|---|---|
| 0.5.0 | `FeatureFlagOverrides` | table `feature_flag_overrides` |
| 0.6.0 | `DashboardLayout` | table `dashboard_layout` |
| 1.0.0 | none | |
| 1.1.0 | `QuizTables` | tables `quizzes`, `quiz_steps`, `quiz_snapshots`, `quiz_sessions` |

Rules for the upgrade:

- Run `admin-kit migrate` before the new version serves traffic, or set `ApplyMigrationsOnStart`
  for a local host. Run it once, from one process.
- A host that grants the runtime role by hand must grant each new table. Use
  `admin-kit migrate --grant-to <runtime-user>` to do it. SQLite has no roles.
- The 1.0.0 test suite applies the current migrations on top of the schema of 0.3.0 (PostgreSQL)
  and 0.5.2 (PostgreSQL, SQL Server, SQLite) with rows in every table. A shipped migration never
  changes in 1.x: a test pins its hash.
- A table that you do not use (for example the quiz tables) stays empty. You can leave it.

## StoreBilling 1.1

Only hosts that use `AdminKit.StoreBilling` need this part.

`AdminKit.StoreBilling` needs `StoreBilling.Entitlements` 1.1.0 or later (the range is
`[1.1.0, 2.0.0)`). The subscription widgets read the statistics queries that StoreBilling 1.1.0
adds. A host on StoreBilling 0.3.x or 1.0.x gets a NU1608 warning from the restore. Upgrade in
this order:

1. Upgrade `StoreBilling.Entitlements` and the store packages to 1.1.0 or later.
2. The EF Core entitlements store has a different setup in StoreBilling 1.x than in 0.3.x. Use the
   table in [store-billing.md](store-billing.md#ef-core-store-by-storebilling-version).
3. Add and apply a migration of your own `DbContext` that StoreBilling 1.1.0 needs for its
   statistics:

   ```bash
   dotnet ef migrations add StoreBilling11 --context MyDbContext
   ```

4. Upgrade the AdminKit packages to 1.1.0.

The subscription widgets count events from the time that the host runs StoreBilling 1.1.0. They
say so on the dashboard. There is no back-fill. A widget is hidden when the store does not
implement `ISubscriptionStatisticsQueries`.

## Check the result

- The host starts with no error about a reserved ID or a missing package.
- `/admin` shows the sign-in page. After sign-in, the dashboard shows the widgets of your modules.
- The user list and the audit log open. Their dates show in the admin time zone.
- The roles page lists your module permissions. A permission that you renamed is granted again.
- `dotnet MyApp.dll admin-kit migrate` prints that nothing is left to apply.

## If something fails

| Symptom | Cause | Fix |
|---|---|---|
| The start fails with "reserved" | A module or menu group ID is reserved | Rename it. See [1.0.0: reserved IDs](#100-reserved-ids). |
| `CS0535` or `CS0246` on `IsAvailable` | The interface is async | See [1.0.0: `IAdminWidgetAvailability`](#100-iadminwidgetavailability-is-async). |
| `CS0246`: `UseNpgsql` not found | The database package is missing | Add `AdminKit.PostgreSql`. |
| NU1608 on `StoreBilling.Entitlements` | StoreBilling is older than 1.1.0 | See [StoreBilling 1.1](#storebilling-11). |
| A relation error on a missing table | A migration did not run | Run `admin-kit migrate`. |
| An entity list shows names where it showed keys | Implicit references | Add `.NoReference()` to the field. |
