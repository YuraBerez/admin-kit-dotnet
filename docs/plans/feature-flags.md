# Implementation plan: feature flags and remote config (#95)

> Historical plan; the current name is `AddFiles`. `AddAdminFiles` is deprecated in 1.x. See [api-audit-1x.md](../api-audit-1x.md).

- Issue: #95 (`AdminKit.FeatureFlags`: feature flags and remote config module).
- Status: round 2. Round 1 (84ed482) got a plan review with four 🟠 and one 🟡 items, and the
  owner added dynamic keys (section 3.4). All items are folded in (revision log at the end). The
  owner accepted the recommended answers of Q1 to Q14.
- Decision: [ADR-0014](../adr/0014-feature-flags-module.md) (ACCEPTED).
- Fixed decisions that apply: ADR-0003 and ADR-0012 (own context, one migration for each
  provider), ADR-0005 (permissions), ADR-0006 (module API), ADR-0008 (no new dependency here),
  ADR-0009 and ADR-0010 (public API, public `.razor`).
- Builds on merged code only: `AdminKitBuilder.AddModule`, `IAdminModuleBuilder`,
  `IAdminAuthorization`, `IAdminUnitOfWork`, `IAdminAuditLog`, `AdminPage`, the dialects of the
  three provider packages, `scripts/add-migration.sh`.

## 1. Scope

| In #95 | Section |
|---|---|
| Package `AdminKit.FeatureFlags`: module, page, service, declarations in code (the whitelist) | 2, 3, 8 |
| Table `feature_flag_overrides` in the AdminKit database, one migration for each provider | 5 |
| A configuration source that applies the overrides, with a polling reload on every process | 4 |
| `IOptions<T>` that shows the current value (`AddLiveOptions<T>`) | 4.5 |
| Value types: bool flags (first), then string, integer, number and JSON for remote config | 3.2 |
| Dynamic keys: an admin creates a typed key at runtime under a fixed prefix, with no deploy | 3.4 |
| Dependency rules from the host: errors that refuse a change, warnings that need a confirmation | 6 |
| Audit of each set and reset (who, old value, new value, reason) | 7 |
| Permissions `flags.view` and `flags.manage` (sensitive) | 7 |
| A reader for a second process (a worker) with no admin UI | 4.6 |
| An optional client endpoint for the values that the host marks public | 9 |
| Host guide `docs/feature-flags.md` with examples | 13 |

| Not in #95 | Why |
|---|---|
| Per-user targeting, segments, percentage rollouts, A/B tests | Out of scope (issue). A separate experiments library does this |
| Scheduled changes, expiry of an override | Out of scope (issue) |
| Free-form keys outside the dynamic prefix, secrets | Never. Declared keys, and dynamic keys under the prefix only (section 10) |
| Rename of a dynamic key | A rename breaks clients silently. Delete and create instead (Q15) |
| Push of a change to other processes (a message bus, `LISTEN/NOTIFY`) | Polling works on all three databases with no new dependency. The bound is in section 4.4 |
| A history page of values | The audit page already shows each change with a filter on target type `feature_flag` |

## 2. Packages and project layout

```text
src/AdminKit/Data/                       core (friend assembly rule, ADR-0012 and ADR-0014)
  AdminFeatureFlagOverride.cs            internal entity, model in AdminKitDbContext
  AdminDbErrors.cs                       + IsMissingTable (PostgreSQL 42P01, SQL Server 208, SQLite "no such table")
src/AdminKit.PostgreSql|SqlServer|Sqlite/Migrations/
  <ts>_FeatureFlagOverrides.cs           one migration for each provider (scripts/add-migration.sh)
src/AdminKit.FeatureFlags/               Razor SDK; ProjectReference AdminKit (exact version)
  AdminKitBuilderFeatureFlagsExtensions.cs  public: AddFeatureFlags(configuration, configure)
  FeatureFlagReaderServiceCollectionExtensions.cs public: AddAdminKitFeatureFlagReader(...)
  AdminFeatureFlagsBuilder.cs            public: declarations, rules, options, AddLiveOptions<T>
  Definitions/                           public definition types for each value type
  IAdminFeatureFlagRule.cs, AdminFeatureFlagRuleContext.cs   public: the rule port
  RemoteConfigEndpointRouteBuilderExtensions.cs public: MapAdminKitRemoteConfig(pattern)
  FlagsConfigurationSource.cs, FlagsConfigurationProvider.cs internal: the sink in IConfiguration
  FlagsPoller.cs                         internal: IHostedLifecycleService, reads the table
  FlagsCatalog.cs, FlagValueParser.cs, FlagRuleRunner.cs, FlagsStartCheck.cs   internal
  FlagsService.cs                        internal: the only path from the UI to the table
  LiveOptions.cs                         internal: IOptions<T> over IOptionsMonitor<T>
  FlagsModule.cs                         internal IAdminModule (Id "flags")
  DynamicKeys/                           internal: name rules, stored schema, create and delete (PR 3)
  Pages/ (FlagsPage.razor, dialogs), Resources/, wwwroot/flags.css
  PublicAPI.Shipped.txt / PublicAPI.Unshipped.txt
tests/AdminKit.FeatureFlags.Tests/       unit and bUnit tests
tests/AdminKit.Database.Shared/FeatureFlagSuite.cs   provider matrix (linked into the three database test projects)
```

- **The table is in the core model** (ADR-0014, Q1). `AdminKitDbContext` has the internal entity
  `AdminFeatureFlagOverride`. The provider packages carry the migration. A host that does not
  use the package gets an empty table. This is the cost of one schema and one migration set for
  each provider (ADR-0012); a module context with its own migrations needs three more provider
  packages.
- **`AdminKit.FeatureFlags` is a friend assembly of `AdminKit`** (`InternalsVisibleTo`), as the
  provider packages are. It uses `AdminKitDbContext`, `AdminDbContextFactory`, `AdminUnitOfWork`,
  `AdminDbErrors` and the audit redaction name list. So it sets `ExactProjectReferenceVersions`
  and packs `AdminKit` as an exact dependency (`[x.y.z]`).
- **No new dependency.** `Microsoft.Extensions.Configuration`, `Options` and `Hosting` are in the
  shared framework. `System.Text.Json` parses JSON values.
- **Package validation.** The project sets `<AdminKitFirstRelease>true</AdminKitFirstRelease>`
  until its first release.
- **Not packed before PR 4.** PR 1 to PR 3 set `<IsPackable>false</IsPackable>`, so a tag between
  the PRs cannot publish a package without its page, and the release check "Exactly ten packages"
  stays true. PR 4 removes the line and changes the release count to eleven in the same commit.
- **Razor project.** The project uses the Razor SDK from PR 1 and sets
  `<NoWarn>$(NoWarn);RS0041</NoWarn>` (ADR-0010), as `AdminKit.Files` does. PR 1 adds both Razor
  module projects (`AdminKit.Files`, `AdminKit.FeatureFlags`) to the RS0041 list in `AGENTS.md`.
- Target `net10.0` only.

## 3. Declarations (the whitelist)

### 3.1 Registration

```csharp
// Program.cs (web host)
builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString))
    .AddFeatureFlags(builder.Configuration, Flags.Declare);

// Shared by the web host and the worker, so both read the same keys.
static class Flags
{
    public static void Declare(AdminFeatureFlagsBuilder f) => f
        .AddFlag("Checkout:NewFlow", d => { d.Description = "New checkout pages"; d.Group = "Checkout"; })
        .AddFlag("Search:Suggestions", d => d.Default = true)
        .AddString("Banner:Text", d => { d.MaxLength = 200; d.Public = true; })
        .AddInteger("Search:PageSize", d => { d.Min = 10; d.Max = 100; d.Default = 20; })
        .AddNumber("Pricing:Discount", d => { d.Min = 0m; d.Max = 0.5m; })
        .AddJson("Home:Sections", d => { d.MaxBytes = 4096; d.Public = true; })
        .Requires("Checkout:NewFlow", "Search:Suggestions")
        .RequiresConfiguration("Checkout:NewFlow", "Payments:Endpoint")
        .AddRule<CheckoutRule>()
        .AddLiveOptions<CheckoutOptions>();
}
```

- `AddFeatureFlags(IConfigurationBuilder configuration, Action<AdminFeatureFlagsBuilder>)`
  registers the module, the services and the poller, and adds the configuration source to
  `configuration`. Call it once. A second call throws.
- **Key.** A configuration key: 1 to 8 segments joined by `:`, each segment
  `[A-Za-z][A-Za-z0-9_]*`, at most 200 characters. Keys are case-insensitive (as
  `IConfiguration`); two keys that differ only in case stop the start. The declared text is the
  canonical form. It is stored in the table and shown on the page.
- **Common properties.** `Description` and `Group` (a text, or a resource key of
  `f.UseStrings<T>()`), `Public` (default false, section 9), `Default` (the code default, typed).
- **Limits.** At most 500 declared keys. A value is at most 16 KB as UTF-8 (a `MaxLength` or
  `MaxBytes` can set it lower).

### 3.2 Value types

| Type | Method | Stored text | Checks |
|---|---|---|---|
| Bool | `AddFlag` | `true` or `false` | `bool.TryParse`; the page uses a switch |
| String | `AddString` | the text | `MaxLength` (default 1,000), optional `Pattern` (a regular expression with a timeout of 100 ms), no control characters other than tab and line feed |
| Integer | `AddInteger` | invariant `long` | `Min`, `Max` |
| Number | `AddNumber` | invariant `decimal`, `R` form | `Min`, `Max`; no NaN, no infinity |
| JSON | `AddJson` | minified JSON | valid JSON, depth at most 32, `MaxBytes`, an optional `Validate(JsonElement)` that returns an error text or null |

- **JSON is one value** (Q6). The provider gives the JSON text at the key. It does not flatten it
  into child keys. A flattened override cannot remove the child keys of a lower source (for
  example the third item of a default array), so the result would mix the two. The host reads the
  value with `JsonSerializer.Deserialize<T>(configuration["Home:Sections"]!)` or binds it to a
  `string` property. The start fails when a JSON key has child keys in the configuration, and
  the message says to write the default as one string.
- **A type mismatch is not a crash.** A configuration default that does not parse as its type
  gives a start warning and the row state "Default not valid". A stored override with another type
  (the declaration changed) or a text that does not parse is ignored (section 4.3).

### 3.3 Start checks (one `OptionsValidationException` with all problems)

- Key syntax, duplicates (case-insensitive), more than 500 keys, limits out of range.
- **No secret-like key.** Each segment is split into words (at `_`, at digits, and before each
  upper case letter that follows a lower case letter; then lower case). A key is refused when a
  word, or two adjacent words joined, is in a fixed list: `password`, `passwd`, `passphrase`,
  `pwd`, `secret`, `secrets`, `apikey`, `privatekey`, `accesskey`, `signingkey`, `encryptionkey`,
  `clientsecret`, `connectionstring`, `connectionstrings`, `credential`, `credentials`,
  `accesstoken`, `refreshtoken`, `bearertoken`, `idtoken`, `sastoken`; or when a whole segment is
  `token`; or when the first segment is `ConnectionStrings`. Whole words only, not substrings:
  `HotPaths`, `Footprint`, `Recovery` and `MaxTokens` pass; `ApiKey`, `Api_Key`, `ClientSecret`,
  `AccessToken`, `Token` and `DbPassword` are refused. The same check applies to dynamic key names
  (3.4).
- A JSON key with child keys in the configuration (3.2).
- A rule or `Requires` that names a key that is not declared; `Requires` on a key that is not a
  bool.
- The configuration source is missing, or a provider after it sets a declared key (an override of
  that key could never win). The message names the key and the provider type. Add the source
  last, after Key Vault or other remote sources. `LaterSources = AdminFeatureFlagLaterSources.Warn`
  turns this one check into a start warning (default `Fail`, Q11).
- **Test hosts.** `WebApplicationFactory` adds the sources of `ConfigureAppConfiguration` after the
  sources of `Program.cs`, so after the flags source. Such a source that sets a declared key fails
  the start. Three ways out, all in the guide: (1) the test sets the value as an override (through
  the service or a row), as production does; (2) the test sets only keys that are not declared;
  (3) the test host sets `LaterSources = Warn` (for example when the environment is `Testing`).
  The AdminKit test host uses (1) and (3).
- `ReloadInterval` outside 5 seconds to 10 minutes.

### 3.4 Dynamic keys (owner decision, PR 3)

A declared key is in code and can override a server configuration key. A **dynamic key** is made
by an admin on the page, at runtime, with no deploy. It is remote config for clients first, and the
server can read it too, but only under its own prefix.

```csharp
f.AllowDynamicKeys(d => { d.Prefix = "RemoteConfig"; d.MaxKeys = 200; });
```

- **Off by default.** `AllowDynamicKeys` turns them on. `Prefix` (default `RemoteConfig`) is a
  valid key path of 1 to 3 segments. `MaxKeys` is 1 to 1,000 (default 200). The total size of all
  dynamic values is at most 1 MB (`MaxTotalBytes`, 64 KB to 4 MB).
- **Full key** = `<Prefix>:<name>`. The page shows the name; `IConfiguration` and the endpoint use
  the full key.
- **Name rules.** 1 to 4 segments joined by `:`, each segment `[A-Za-z][A-Za-z0-9_]*`, at most 100
  characters. Unique without case (the canonical case is the case at create). The secret-like word
  check of 3.3 applies.
- **Isolation.** A dynamic key can never set a key outside the prefix, and can never shadow a
  declared key or a configuration key:
  - Start check: the prefix is not a declared key, not a parent of one, and not a child of one.
  - Create check: refused when a configuration provider below the flags source has a value or a
    child at the full key or at a parent of it under the prefix, or when another dynamic key is its
    parent or child (`Promo` and `Promo:Text` cannot both exist: one key cannot be a value and a
    section).
  - Poller check: a dynamic row is ignored when its key is not under the prefix, or when a lower
    provider now has a value at the full key (a later deploy added it). The page shows "Ignored
    (shadows configuration)". So the configuration from the deploy always wins.
- **Stored schema.** Each dynamic row stores its schema as JSON in the column `schema`:
  `{ "type", "min", "max", "maxLength", "maxBytes", "description", "public" }` (the members that
  apply to the type). The limits are the same as 3.2, with the same hard caps. A dynamic key has no
  `Pattern` (an admin regular expression is a denial of service risk) and no `Validate` delegate.
- **Operations** (all need `flags.manage`, a reason, and the version that the page showed):
  - Create: name, type, schema, first value. Audit `flags.create`.
  - Set value: as a declared key (section 7). Audit `flags.set`.
  - Edit schema: description, `public`, limits. The type cannot change (delete and create). A new
    limit that the current value does not pass is refused. Audit `flags.schema`, with the old and
    new schema.
  - Delete: removes the row. Audit `flags.delete`, with the last value and schema in `before`.
  - No rename (Q15).
- **Rules and options.** Host rules (6) see dynamic keys through `GetValue(fullKey)`. A rule
  cannot name a dynamic key at start (it does not exist yet). Options validation (4.5) applies
  when a live options `sectionPath` covers the full key.
- **Workers.** The reader (4.6) applies dynamic rows with the same checks. It needs
  `AllowDynamicKeys` with the same prefix; a different prefix ignores the rows.

## 4. Runtime: configuration source, poller, reload

### 4.1 Effective value and source

For each declared key the page and the endpoint show one value and one source, in this order:

1. **Override**: a valid row in `feature_flag_overrides`.
2. **Configuration**: the value of the configuration providers below the flags source
   (appsettings, environment variables, Key Vault). The service reads each lower provider with
   `TryGet`, from the last to the first.
3. **Code default**: `Default` of the declaration.
4. **Not set**: no value. A bool flag that is not set reads as false in the host's binder; the page
   says "Not set".

The code default is not put into `IConfiguration` (Q14). It is only shown, and used by the
endpoint. The host keeps its own defaults in its options classes.

### 4.2 Source and provider

- `FlagsConfigurationSource` holds one `FlagsConfigurationProvider`. `Load()` does nothing: the
  provider is a sink. The poller sets its data.
- `Set(IReadOnlyDictionary<string, string>)` swaps the data under a lock when it differs, and
  only then calls `OnReload()` (outside the lock). The same data gives no reload, so the options
  monitors do not rebuild their values every poll.
- The provider holds only declared keys. A row for any other key (a removed declaration, or a
  row written straight to the database) never enters `IConfiguration`. So write access to the
  table cannot set `ConnectionStrings:*`, `Logging:*` or any other key that is not declared.

### 4.3 Poller

`FlagsPoller` is an `IHostedLifecycleService` that the module registers after `AddAdminKit`.

- **First read in `StartingAsync`.** It runs after the AdminKit start service (registration
  order), so `ApplyMigrationsOnStart` has made the table. A host with
  `ServicesStartConcurrently = true` can read before the migration: a missing table counts as an
  empty table, and the next poll reads again.
- **Read.** One query `SELECT kind, key, value_type, value, schema, version` with `AsNoTracking`,
  outside a unit of work, on the runtime data source. **One budget of 5 seconds covers the whole
  read**: one `CancellationTokenSource` of 5 seconds covers the pool wait, the connection open and
  the query. A read that is not done in 5 seconds is cancelled and counts as a read error. The
  table has one row for each declared key and at most `MaxKeys` dynamic rows, so the read is small.
- **Filter.** A `declared` row is used only when its key is declared (case-insensitive match to the
  canonical key), its `value_type` is the declared type, and its value passes **all** checks of the
  current declaration: parse, `Min` / `Max`, `MaxLength`, `Pattern`, JSON depth and `MaxBytes`,
  and `Validate`. A `dynamic` row is used only under the rules of 3.4 and its stored schema. Any
  other row is ignored, and the page shows "Ignored" with the cause (type changed, value not
  valid, not declared, shadows configuration). So a direct write of an out-of-range value, or a
  new release that lowers `Max`, never puts into `IConfiguration` a value that the declaration does
  not allow. The ignored keys go to the log once for each change of the set, with the key and the
  cause, never the value.
- **Then** a `PeriodicTimer` on `TimeProvider` with `ReloadInterval` (default 30 seconds). The first
  tick has a random offset in `[0, ReloadInterval)`, so replicas that start together do not poll
  together.
- **Errors.** A read error keeps the last data. The first error logs a warning with the exception
  type; later errors log at debug level until a read succeeds, which logs an information line. The
  poller never throws out of its loop. A cancel at stop ends the loop.
- **Same process.** After the service commits a set or a reset, it calls
  `poller.RefreshNowAsync()`, so the admin's own process applies the change at once.
- **Start during a database outage.** By default the process starts with the configuration
  values (no overrides) and applies them at the first good read. `RequireInitialLoad = true`
  makes the start fail when the first read fails (Q5). A kill switch that is "off" by an
  override can otherwise be "on" in a new replica until the database is back.
- Read before the host starts: code that reads the configuration in `Program.cs` before
  `app.Run()`, or a service that the container makes before `StartingAsync`, sees only the
  configuration values. The guide says that a key that decides a service registration needs a
  restart and is a bad candidate for a flag.

### 4.4 The multi-process bound

For each process (replica, worker, job) that reads the database without errors:

> A committed set or reset applies in the process at most `ReloadInterval` + 5 seconds (the read
> budget: pool wait, connection open and query) after the commit. With the defaults this is 35
> seconds. The admin's own process applies it before the save returns.

- `IOptionsMonitor<T>.OnChange` and the reload token fire in that same poll. `IOptionsSnapshot<T>`
  shows it in the next scope. `IOptions<T>` shows it only through `AddLiveOptions<T>` (4.5).
- There is no order between processes: for up to the bound, two replicas can give different
  values. The guide says so. A flag must be safe in both states for that time.
- The bound does not hold while a process cannot read the database. That process keeps its last
  values (or the configuration values, when it never read).
- The tests prove the bound with a fake `TimeProvider` and two hosts on one database (section 12).

### 4.5 `AddLiveOptions<T>(sectionPath)`

- `AddLiveOptions<T>(string sectionPath)` registers `IOptions<T>` as `LiveOptions<T>` (closed
  generic, it replaces the default registration for that `T` only):
  `Value => IOptionsMonitor<T>.CurrentValue`. So a consumer that injects `IOptions<T>` sees a
  change with no code change. `sectionPath` is the section that the host binds to `T` (for example
  `"Checkout"`); it must be a valid key path.
- The consumer must read `Value` at each use and must not keep the object in a field. The guide
  says so.
- The host binds the options with `BindConfiguration` or `Configure<T>(section)`, so the monitor
  has a change token source.
- **Validation.** A change that makes `T` not valid would make `CurrentValue` throw in every
  consumer. So the service checks each live options type whose `sectionPath` is the changed key,
  a parent of it, or a child of it:
  1. Build a candidate configuration: the host `IConfiguration` as a chained source, then an
     in-memory source on top with the fresh override rows (section 7, "fresh read") and the
     candidate change. A reset removes the key from the top source, so the lower value shows.
  2. `candidate.GetSection(sectionPath).Bind(new T())` (the same binder as `BindConfiguration`).
  3. Run every `IValidateOptions<T>` of the container with `Options.DefaultName` (this includes
     `ValidateDataAnnotations` and `Validate(...)` delegates). A failure refuses the change with
     the validator messages.
- **Limits** (in the guide and the XML docs): only the default (unnamed) options are checked;
  `Configure` and `PostConfigure` delegates in code are not replayed, so a validator that depends
  on them can pass here and fail later; a host that binds `T` from another path than
  `sectionPath` gets the wrong check. The check runs in the admin process only; a worker with
  other validators is the host's job.

### 4.6 Reader for a second process

```csharp
// Worker Program.cs: no admin UI, no auth, no Data Protection check.
builder.Services.AddAdminKitFeatureFlagReader(builder.Configuration,
    o => o.UseNpgsql(connectionString), Flags.Declare);
```

- Registers the core data access only (data source, context factory, dialect) through a new
  internal core method, plus the source, the poller and the live options. No module, no pages,
  no audit, no rules (it does not write).
- It throws when `AddAdminKit` is in the same container: the web host uses `AddFeatureFlags`.
- The reader needs only `SELECT` on `feature_flag_overrides`. The guide gives the grant for a
  read-only database user on PostgreSQL and SQL Server.
- The same declarations give the same filter (4.3) in both processes.

## 5. Data and migrations

Table `feature_flag_overrides` (schema `admin`; SQLite: `admin_feature_flag_overrides`):

| Column | PostgreSQL | SQL Server | SQLite | Notes |
|---|---|---|---|---|
| `key` | `text` (PK) | `nvarchar(200)` `Latin1_General_100_BIN2` (PK) | `TEXT` `BINARY` (PK) | the canonical key (declared key, or the full dynamic key) |
| `kind` | `text` + check (`declared`, `dynamic`) | `nvarchar(16)` + check | `TEXT` + check | |
| `schema` | `jsonb`, null | `nvarchar(max)` with `ISJSON`, null | `TEXT` with `json_valid`, null | the stored schema of a dynamic key (3.4); a check constraint: null when `kind = 'declared'`, not null when `kind = 'dynamic'` |
| `value_type` | `text` + check (`bool`, `string`, `integer`, `number`, `json`) | `nvarchar(16)` + check | `TEXT` + check | |
| `value` | `text` | `nvarchar(max)` | `TEXT` | the canonical text (3.2); the service limits it to 16 KB |
| `reason` | `text` | `nvarchar(1000)` | `TEXT` | the reason of the last set |
| `updated_at` | `timestamptz` | `datetimeoffset(6)` | `INTEGER` µs | the database time (dialect) |
| `updated_by` | `text` | `nvarchar(200)` | `TEXT` | the admin ID |
| `version` | `integer` | `int` | `INTEGER` | concurrency token, as `roles.version` |

- One migration `FeatureFlagOverrides` for each provider, made with
  `scripts/add-migration.sh FeatureFlagOverrides`, in PR 1. It already has `kind` and `schema`, so
  the dynamic keys of PR 3 need no second migration. A new table only: no backfill, no change to
  existing rows. Safe on an existing database.
- Grants: PostgreSQL `admin-kit migrate --grant-to` grants on all tables of the schema, so a new
  run covers the table. SQL Server grants on the schema, so it is covered. A host that grants by
  hand must add the table. `CHANGELOG.md` says so.
- The existing test "a model change needs a migration for each provider" covers the three sets.
- A reset deletes the row (the history is in the audit log).

## 6. Dependency rules

```csharp
public interface IAdminFeatureFlagRule
{
    ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken ct);
}

public sealed class AdminFeatureFlagRuleContext
{
    public AdminFeatureFlagChange? Change { get; }           // null: the page checks the current state
    public string? GetValue(string key);                     // the effective value after the change; declared keys only
    public bool IsOn(string key);                            // a bool flag; false when not set
    public IConfiguration Configuration { get; }             // for a presence check only
    public void Error(string key, string message);           // refuses the change
    public void Warning(string key, string message);         // the admin must confirm
}
```

- Built-in helpers: `Requires(key, requiredFlag)` (an error when `key` is on and `requiredFlag` is
  off) and `RequiresConfiguration(key, params string[] configurationKeys)` (an error when `key` is
  on and a configuration key is empty). A message never contains a configuration value.
- **On a change** the runner checks the current state and the state after the change. An error
  that is only in the new state refuses the change. An error that is already in the current state
  does not block a change to another key, so an admin can repair a bad state step by step.
  Warnings of the new state go to the confirm step of the dialog; the save needs
  `confirmWarnings: true`, and the audit `after` lists the warning texts.
- **On the page** the runner checks the current state and shows the errors and warnings on the
  rows.
- A rule is a scoped service (`AddRule<TRule>()`), made in a new scope for each run. Each rule has
  5 seconds. A rule that throws or times out refuses the change with a general text (fail closed)
  and logs the rule type and the exception type. On the page it shows "A rule check failed".
- A reset also runs the rules (the value after a reset is the configuration value).

## 7. Service, permissions, audit

- Module ID `flags`, route `/flags`, menu item "Feature flags" in the core group `admin`.
- `flags.view`: read the page. Granted to the built-in role Admin. Not sensitive (Q2).
- `flags.manage`: set and reset, and create, edit and delete of dynamic keys. Sensitive (an MFA
  session). Granted to no built-in role
  (`AdminBuiltInRoles.None`), so only SuperAdmin and custom roles that get it.
- `FlagsService` (internal, scoped) is the only path from the UI. Each method calls
  `IAdminAuthorization.EnsurePermissionAsync` first:
  - `ListAsync()` → rows with the effective value, the source, the configuration value, the
    override (value, who, when, version), the row state and the rule results. Reads with
    `AsNoTracking`.
  - `SetAsync(key, text, expectedVersion, reason, confirmWarnings)` and
    `ResetAsync(key, expectedVersion, reason)` → a result: `Saved`, `Invalid(field messages)`,
    `Refused(rule errors)`, `NeedsConfirmation(warnings)`, `Conflict`, `NotFound`.
- **Order of a set or a reset:**
  1. Permission, then the key is declared (or a valid dynamic key), then parse and the declared
     checks.
  2. **Fresh read.** Read all rows of the table now (not the process `IConfiguration`, which can
     be up to the bound old). Keep the set of (key, version) pairs that the read saw.
  3. Options validation (4.5) and rules (6) on the state from the fresh read plus the change.
  4. One unit of work: `LockTransactionAsync(AdminLock.FeatureFlags)` (a new lock name; PostgreSQL
     `pg_advisory_xact_lock`, SQL Server `sp_getapplock`, SQLite the write lock of
     `BEGIN IMMEDIATE`). Read the (key, version) pairs again. When the set differs from step 2,
     the result is `Conflict` and nothing is written. Else upsert or delete with the version
     check, write the audit entry, commit.
  5. `RefreshNowAsync`.
- **Why the lock.** A per-row version does not stop write skew: admin A turns
  `Search:Suggestions` off while admin B turns `Checkout:NewFlow` on, and each check sees the old
  other value, so both pass `Requires`. With the lock and the second read of all versions, the
  second commit sees that A changed a row and returns `Conflict`. The page then loads again and
  the rules run on the new state. The lock is held only for the short write, not during the rules.
- **Concurrency.** `expectedVersion` is the version that the page showed (null: no row). An
  insert when a row exists, or an update or delete with an old version, gives `Conflict`; the
  page reloads the row. A unique key violation on insert (`AdminDbErrors`) is also `Conflict`.
- **Reason.** Required for set and reset: 1 to 1,000 characters after trim (as the action
  reason).
- **Audit** (Q3). The change is in the AdminKit database, so the entry is written with
  `IAdminAuditLog.WriteAsync` in the same unit of work as the row: both commit, or neither.
  (`WriteAroundAsync` is for a call outside the AdminKit transaction; it would allow a saved
  override without its entry.) Entry: action `flags.set` or `flags.reset` (dynamic keys also
  `flags.create`, `flags.schema`, `flags.delete`, 3.4), target type
  `feature_flag`, target ID the key, `before` = `{ value, source }`, `after` = `{ value, source,
  warnings }`, reason. A refused or invalid change writes nothing (nothing changed); a database
  error rolls back both.
- No secret values: the declarations exclude secret-like keys (3.3), so the values in `before`
  and `after` are not redacted. String values are not scanned by the redaction (architecture).

## 8. The page

`/flags` (`flags.view`). Text with Razor encoding only; no `MarkupString`.

| State | What the admin sees |
|---|---|
| Loading | A skeleton of the list |
| No declarations | "No feature flags are declared." and a link to the guide |
| List | Groups (by `Group`, then "Other"), rows sorted by key. Columns: key and description, type, effective value, source chip (Override, Configuration, Code default, Not set), last change (admin and time, for an override), badges (Public, warning, error). A filter field filters by key and description on the client |
| Overrides not readable | Alert "The overrides cannot be read. The list shows the configuration values." with Retry. Set and reset are off |
| Row: override | Source chip "Override", the configuration value under the value ("Configuration: false") |
| Row: override ignored | Chip "Ignored" with the cause ("type changed", "value not valid"). Reset only |
| Row: default not valid | Warning "The configuration value is not a valid <type>" |
| Row: rule warning or error | The rule message under the row |
| Removed keys | A section "Overrides of keys that are not declared": key, value type, last change; Reset only (Q10) |
| Dynamic keys (PR 3) | A section "Dynamic keys (<Prefix>)" with "New key" and a count "12 of 200 keys, 40 KB of 1 MB". Each row: name, type, value, Public badge, last change; Edit, Edit schema, Delete |
| Dynamic keys off | The section does not show |
| Quota reached | "New key" is off with the text "The limit of 200 keys is reached." |
| View only | No Edit, Reset, New key or Delete control without `flags.manage` |
| MFA step-up | `flags.manage` without an MFA session: the controls show, and the standard step-up link opens on use |

- **Edit dialog** (`flags.manage`): bool → a switch; string → a text field with a counter;
  integer and number → a numeric field (invariant format, the culture of the admin only for
  display); JSON → a monospace text area with the parse error under it. Reason is required. The
  dialog shows the value that applies now and its source.
  - Field errors show on the field. Rule errors show above Save and block it.
  - Warnings show as a list with the check box "I understand"; Save stays off until it is set.
  - Conflict: "Another admin changed this value. The row was loaded again." The dialog keeps the
    text that the admin typed.
  - After Save: a snackbar "Saved. Other processes apply it within <N> seconds." (N = the bound).
- **Reset dialog**: shows the value after the reset and its source; reason is required; the same
  rule, conflict and snackbar behavior.
- **New key dialog** (PR 3): name (the full key shows under the field as the admin types; name
  errors show at once: syntax, secret-like word, exists, shadows configuration, parent or child of
  a key), type (a select; fixed after create), the type editor for the limits (string: max length;
  integer and number: min and max; JSON: max bytes), description, Public switch with the text
  "Clients can read this value without an admin sign-in when the host allows it.", first value
  (the editor of the type, checked against the limits), reason.
- **Edit schema dialog**: the same type editor without the type and the name; a limit that the
  current value does not pass shows on the field.
- **Delete dialog**: shows the full key, the current value and, for a public key, "Clients that
  read this key get no value after the delete."; reason is required.
- Styles: MudBlazor wrapper components and `flags.css` only for layout. 360 px: the table becomes
  stacked cards (as the existing lists), no horizontal scroll; long keys and JSON wrap.

## 9. Client endpoint (optional)

```csharp
app.MapAdminKitRemoteConfig("/remote-config");                     // the host's default policy
app.MapAdminKitRemoteConfig("/remote-config").AllowAnonymous();    // explicit opt-out
```

- Returns an `IEndpointConventionBuilder`. It calls `RequireAuthorization()` by default, as the
  architecture rule for client endpoints says (section "Later: client endpoints"). The host opts
  out with `AllowAnonymous()` or sets its own policy and rate limit.
- `GET` only. The body has only the declared keys with `Public = true` and the dynamic keys with
  `public: true`, by their full keys:
  `{ "values": { "Banner:Text": "Hello", "Home:Sections": [ ... ] } }`. Bool and numbers are JSON
  values; JSON values are embedded as JSON. A key with no value, or with a value that does not
  parse, is left out (logged once).
- No metadata: no description, source, admin or time.
- `ETag` (SHA-256 of the body) and `If-None-Match` → 304. `Cache-Control: no-cache`.
- It is outside the admin path and does not use the admin cookie or scheme (T2 stays).
- The values come from the `IConfiguration` of the process, so the bound of 4.4 applies.
- This changes the architecture text "a client endpoint returns only data for the current app
  user": remote config is the same for every caller and the host marks each key public. The
  architecture section gets this exception.

## 10. Security

| # | Threat | Control |
|---|---|---|
| S1 | A secret goes to the table, the page, the audit or the endpoint | Only declared keys change; a secret-like key name stops the start (3.3); the guide says to never declare a secret |
| S2 | Write access to the table sets any configuration key (`ConnectionStrings`, `Logging`, auth settings) | The provider holds declared keys only (4.2); the reader filters by the declarations |
| S3 | An admin without the right changes a flag | `flags.manage` is sensitive (MFA session) and granted to no built-in role; each service method checks it again at action time |
| S4 | A change with no trace | One unit of work for the row and the audit entry (7) |
| S5 | A value breaks the host (bad type, options validation, a missing dependency) | Type checks (3.2), options validation (4.5), rules (6) |
| S6 | Stored XSS through a string or JSON value | Razor encoding; JSON shown as text in `<pre>` |
| S7 | A large value or many polls load the database | 16 KB per value, 500 keys, one small read for each process each interval (default 30 s) |
| S8 | The endpoint leaks values | `Public = true` keys only; authorization by default; no metadata |
| S9 | Regular expression denial of service in `Pattern` | A timeout of 100 ms; the pattern comes from host code, not from an admin |
| S10 | A host declares a security setting as a flag (for example "MFA required") | The guide warns. AdminKit cannot know the meaning of a key |
| S11 | A dynamic key sets or shadows a server key | Only under the prefix; create and poller checks against declared keys and lower providers (3.4); a deploy value always wins |
| S12 | Many or large dynamic keys | Off by default; `MaxKeys` and `MaxTotalBytes`; 16 KB per value |
| S13 | Write skew between two admins passes a rule | Fresh read and `AdminLock.FeatureFlags` with a version set check (7) |

The architecture threat table gets two rows: configuration injection through the table (S2) and
the public endpoint (S8).

## 11. Errors and logs

- A parse or rule error is a result, not an exception. The page shows the message.
- A database error during a set or reset rolls back, logs the exception, and the page shows a
  general error text. No value goes to the log.
- The poller logs the key and the cause for an ignored row, never the value.
- The service never logs a value. A value is in the audit only.

## 12. Tests

STDD: the scenarios of section 14 are written first as failing tests.

| Layer | Where | What |
|---|---|---|
| Unit | `tests/AdminKit.FeatureFlags.Tests` | declarations and start checks (every rule of 3.3, all problems in one exception; the secret word table, with `HotPaths`, `Footprint`, `Recovery`, `MaxTokens` passing; `LaterSources` `Fail` and `Warn`); the candidate binding for `AddLiveOptions<T>(sectionPath)` (parent, child and same path; reset shows the lower value); parsers for each type (bounds, culture, NaN, depth, size, pattern timeout); source and provider (no reload for the same data, one reload for a change, keys outside the declarations ignored, case-insensitive keys); effective value and source with stacked in-memory providers; the rule runner (new error refuses, old error does not block, warning needs confirmation, throw and timeout fail closed); `LiveOptions<T>`; options validation of a candidate; the service with NSubstitute (permission first on every method, result types, audit entry content) |
| Component | same project (bUnit) | each state of section 8; the editors for each type; view only; conflict; the warning confirm; the "not readable" alert |
| Provider matrix | `tests/AdminKit.Database.Shared/FeatureFlagSuite.cs`, run by the PostgreSQL, SQL Server and SQLite projects | the migration makes the table with the `kind` and `schema` checks; set, reset and list round trip; audit entry in the same unit (an audit failure rolls back the row); the version conflict; a unique violation on a parallel insert gives `Conflict`; write skew: two parallel sets on two keys with a `Requires` rule, one returns `Conflict` (the lock and the version set check); the poller on a missing table (before the migration) and after it; a row written straight to the table with an out-of-range value, a wrong type, or an undeclared key is ignored; a key with a different case; a 16 KB value; the read budget cancels a slow read (a held lock in a second connection) |
| Multi-process | same suite | two hosts on one database, each with its own configuration root and a fake `TimeProvider`: a set in host A; host B shows the old value before the interval and the new value after it, through `IConfiguration`, `IOptionsMonitor<T>`, `IOptions<T>` with live options, and `IOptionsSnapshot<T>`; a database error in host B keeps the last value; the reader-only host gives the same result |
| Integration | `tests/AdminKit.IntegrationTests`, scenario `FeatureFlags` in the test host | deny matrix: `/flags` without `flags.view`, `flags.manage` without MFA; a set through the real circuit (Playwright) shows on the audit page; the endpoint: 401 by default, 200 with `AllowAnonymous`, only public keys, `ETag` and 304; start fails for the bad setups of 3.3 |
| Style | same project, as the shell page style tests | `/flags` at 360 and 1280 px: the stylesheets load, inputs and buttons have a visible border or background, no horizontal overflow, with long keys and a JSON value |
| Packed host | `tests/AdminKit.PackageTests` | `PackagedHost` packs `AdminKit.FeatureFlags`; a host that uses the packed package on SQLite starts, applies an override, and runs the style test at 360 and 1280 px |

Coverage stays at the repo level. The provider matrix needs Docker (PostgreSQL and SQL Server),
as the existing suites.

## 13. Public API (ADR-0009, ADR-0010) and docs

Public: `AddFeatureFlags`, `AddAdminKitFeatureFlagReader`, `AdminFeatureFlagsBuilder` (with
`ReloadInterval`, `RequireInitialLoad`, `LaterSources`, `UseStrings<T>`, the `Add*` methods,
`Requires`, `RequiresConfiguration`, `AddRule<T>`, `AddLiveOptions<T>(sectionPath)`,
`AllowDynamicKeys`), `AdminFeatureFlagLaterSources`, the definition types,
`IAdminFeatureFlagRule`, `AdminFeatureFlagRuleContext`, `AdminFeatureFlagChange`,
`MapAdminKitRemoteConfig`, and `FlagsPage` (public routable component, ADR-0010). Everything
else is internal. Every public member has XML docs and a line in `PublicAPI.Unshipped.txt`.
`IAdminFeatureFlagRule` is a public extension point; it keeps one member.

Docs in the code PRs: `docs/feature-flags.md` (host guide: setup, declarations, types, rules,
live options, worker, endpoint, the bound, what not to declare, read-only grant),
`docs/architecture.md` (packages, data model row, "Feature flags" section, client endpoint
exception, threats), `README.md` package table, `CHANGELOG.md` `[Unreleased]`, ADR-0014 to
ACCEPTED, the sample host.

## 14. Scenarios (Given / When / Then)

| ID | Given / When / Then |
|---|---|
| FF1 | Given declared keys and no rows, when the admin opens `/flags`, then each row shows the configuration value and the source "Configuration" (or "Code default", "Not set") |
| FF2 | Given `Checkout:NewFlow = false` in the configuration, when an admin with `flags.manage` sets it to true with a reason, then one row exists, the row shows `true` and "Override", and `IConfiguration["Checkout:NewFlow"]` is `true` in the same process before the dialog closes |
| FF3 | Given an override in host A, when the interval passes in host B, then host B's `IOptionsMonitor<T>`, `IOptionsSnapshot<T>` and live `IOptions<T>` show the new value, with no restart |
| FF4 | Given an override, when the admin resets it, then the row is gone and every process shows the configuration value within the bound |
| FF5 | Given a set with an empty reason, a reason over 1,000 characters, an undeclared key, or a value of the wrong type, then the result is `Invalid` and nothing is written |
| FF6 | Given `Requires("Checkout:NewFlow", "Search:Suggestions")` and suggestions off, when the admin turns the new flow on, then the change is refused with the rule message and nothing is written |
| FF7 | Given a rule warning for the change, when the admin saves without the confirmation, then `NeedsConfirmation`; with it, the save succeeds and the audit `after` has the warning |
| FF8 | Given a state that already has a rule error on key A, when the admin changes key B, then the change of B is not blocked |
| FF9 | Given each set and reset, then one audit entry `flags.set` or `flags.reset` with target `feature_flag`, the key, the reason, the old and the new value, committed with the row |
| FF10 | Given an admin without `flags.manage`, or with it but without an MFA session, then every write method throws the forbidden exception and the page shows no write control (or the step-up link) |
| FF11 | Given an admin without `flags.view`, then the page is denied and the menu item is hidden |
| FF12 | Given the database is down, when the poller runs, then the last values stay and one warning is logged; when it is back, the new values apply |
| FF13 | Given the migration is not applied, when the host starts, then the start does not fail and the overrides apply after the migration |
| FF14 | Given `RequireInitialLoad = true` and no database, when the host starts, then the start fails |
| FF15 | Given a row for an undeclared key `ConnectionStrings:Default`, then `IConfiguration` does not contain the row value and the page lists the key under "not declared" |
| FF16 | Given a stored override of type `bool` and the key is now declared as `integer`, then the override is ignored, the row shows "Ignored (type changed)", and Reset removes it |
| FF17 | Given a JSON key whose configuration default has child keys, when the host starts, then the start fails and says to write the default as one string |
| FF18 | Given a key named `Payments:ApiKey`, or `ConnectionStrings:Main`, then the start fails and names the key |
| FF19 | Given a configuration provider added after the flags source that sets a declared key, then the start fails and names the key and the provider |
| FF20 | Given two admins edit the same key, when the second saves, then `Conflict` and the row reloads |
| FF21 | Given `AddLiveOptions<CheckoutOptions>` with a validator `MaxItems <= 50`, when the admin sets `Checkout:MaxItems = 80`, then the change is refused with the validator message |
| FF22 | Given `MapAdminKitRemoteConfig("/remote-config")`, when a caller without credentials gets it, then 401; with `AllowAnonymous()`, then 200 with only the `Public` keys and an `ETag`; the same `If-None-Match` gives 304 |
| FF23 | Given a worker with `AddAdminKitFeatureFlagReader`, then it applies the overrides within the bound and registers no admin page, scheme or audit service |
| FF24 | Given the viewport is 360 px or 1280 px, then `/flags` has no horizontal scroll, the controls have a visible border or background, and the stylesheets load, also in a host that uses the packed package |
| FF25 | Given the same data at two polls, then no reload token fires |
| FF26 | Given admin A turns `Search:Suggestions` off and admin B turns `Checkout:NewFlow` on at the same time, with `Requires("Checkout:NewFlow", "Search:Suggestions")`, then exactly one save succeeds and the other returns `Conflict` |
| FF27 | Given a row with `Search:PageSize = 500` written straight to the table and `Max = 100`, then `IConfiguration` does not contain 500 and the page shows "Ignored (value not valid)" |
| FF28 | Given a connection open that does not finish, then the poll is cancelled after 5 seconds and the last values stay |
| FF29 | Given keys `Ui:HotPaths`, `Map:Footprint`, `Account:Recovery`, `Ai:MaxTokens`, then the start passes; given `Ai:ApiKey` or `Ai:Api_Key`, then the start fails |
| FF30 | Given a test host whose `ConfigureAppConfiguration` source sets a declared key, then the start fails; with `LaterSources = Warn`, then it starts and logs a warning |
| FF31 | Given dynamic keys are on with prefix `RemoteConfig`, when the admin creates `Promo:Text` as a public string with max length 100 and a value, then `IConfiguration["RemoteConfig:Promo:Text"]` has the value, the endpoint returns it, and the audit has `flags.create` |
| FF32 | Given `RemoteConfig:Promo:Text` is in appsettings, when the admin creates `Promo:Text`, then the create is refused with "A configuration value already uses this key." |
| FF33 | Given a dynamic key `Promo`, when the admin creates `Promo:Text`, then it is refused (a key cannot be a value and a section) |
| FF34 | Given a dynamic row with the key `Logging:LogLevel:Default` (outside the prefix) written straight to the table, then it never enters `IConfiguration` |
| FF35 | Given a dynamic key and a later deploy that adds the same full key to appsettings, then the dynamic row is ignored and the deploy value applies |
| FF36 | Given `MaxKeys = 2` and two dynamic keys, then "New key" is off and a direct service call returns `Invalid` |
| FF37 | Given a dynamic integer key with value 80, when the admin edits the schema to `Max = 50`, then the change is refused |
| FF38 | Given a dynamic key, when the admin deletes it with a reason, then the row is gone, the key leaves `IConfiguration` within the bound, and the audit `flags.delete` has the last value and schema |
| FF39 | Given dynamic keys are off, then the page has no dynamic section and the service refuses every dynamic operation |

## 15. PR split

Each PR: `scripts/check.sh` passes, a `CHANGELOG.md` entry, `PublicAPI.Unshipped.txt` lines.

1. **PR 1: data and runtime (bool).** The core entity (with `kind` and `schema`),
   `AdminDbErrors.IsMissingTable`, `AdminLock.FeatureFlags`, the three migrations, the internal
   data access method for the reader, the package (`IsPackable=false`) with bool declarations,
   start checks, source, provider, poller, live options with a section path, reader, rules,
   service with permissions, the fresh read and lock, and audit (no page). Unit tests, the
   provider matrix, the multi-process suite. `AGENTS.md` RS0041 list. A separate PR; this plan
   PR stays docs only.
2. **PR 2: the page.** `FlagsPage` with all states for bool, dialogs, bUnit, deny matrix, the
   in-repo style test, `docs/feature-flags.md` (bool part).
3. **PR 3: remote config.** String, integer, number and JSON types, their editors, options
   validation of 4.5 for all types, dynamic keys (3.4) with their dialogs and quotas,
   `MapAdminKitRemoteConfig` and its integration tests, guide part. The table already has `kind`
   and `schema` from PR 1.
4. **PR 4: packaging.** Remove `IsPackable=false` and change the release count to eleven in the
   same commit, `PackagedHost` and the packed style test, the sample host, `README.md`,
   architecture. Closes #95 (Q12).

PR 2 and PR 3 need PR 1 and can run in parallel; they share the page file, so PR 3 merges `main`
after PR 2.

Shared files with other work: `AdminKit.slnx`, `scripts/check.sh` (a "feature flags tests" step),
`.github/workflows/release.yml` (package count +1), `tests/AdminKit.TestHost`,
`tests/AdminKit.PackageTests`, the provider snapshot files. No other open branch changes the model
now.

## 16. Decisions and open questions

| # | Question | Recommended answer |
|---|---|---|
| D1 | Module ID, route, menu | `flags`, `/flags`, group `admin` |
| D2 | Change propagation | Polling in each process (4.3), no bus |
| D3 | New dependency | None |
| Q1 | Where is the table? | **In the core `AdminKitDbContext`, migrations in the provider packages, the package is a friend assembly** (ADR-0014). Other options: the existing `settings` table (no migration, but no type, no version, no reason), or a module context (three more provider packages) |
| Q2 | Permissions | **`flags.view` (Admin role, not sensitive) and `flags.manage` (sensitive, no built-in role).** The issue names only `flags.manage`; with one permission, the page also needs an MFA session to read |
| Q3 | Audit call | **`WriteAsync` in the unit of work of the row (atomic).** The prior design used `WriteAroundAsync`, which allows a change without its entry |
| Q4 | Default interval and range | **30 seconds; 5 seconds to 10 minutes; bound = interval + 5 s** |
| Q5 | Start during a database outage | **Start with the configuration values; `RequireInitialLoad` option, default false** |
| Q6 | JSON shape in `IConfiguration` | **One string value at the key, not flattened** (3.2) |
| Q7 | Number types | **`AddInteger` (`long`) and `AddNumber` (`decimal`)** |
| Q8 | Worker API | **`AddAdminKitFeatureFlagReader(configuration, database, declare)`, refused next to `AddAdminKit`** |
| Q9 | Endpoint authorization default | **Required (architecture rule); opt-out with `AllowAnonymous()`** |
| Q10 | Rows of keys that are no longer declared | **Ignored at runtime, kept in the table, listed on the page with Reset only** |
| Q11 | A source after the flags source sets a declared key | **The start fails** (an override that cannot win is a silent bug); `LaterSources = Warn` for test hosts (3.3) |
| Q12 | `Closes #95` | **Move it from this draft PR to PR 4**; this PR says `Part of #95` after the review |
| Q13 | Rules in the worker | **Not run** (the worker does not write) |
| Q14 | Put the code default into `IConfiguration` | **No.** The host keeps defaults in its options classes; the code default is display and endpoint only |
| Q15 | Rename a dynamic key | **No.** A rename breaks clients that read the old key with no error. Delete and create, each audited |
| Q16 | Dynamic keys on by default | **No.** `AllowDynamicKeys` opt-in, default prefix `RemoteConfig`, 200 keys, 1 MB |
| Q17 | One permission for values and for dynamic key create and delete | **Yes, `flags.manage`.** A separate `flags.keys.manage` can come later without a break of stored roles |
| Q18 | Endpoint key form for dynamic keys | **The full key** (`RemoteConfig:Promo:Text`), the same form as declared keys |

## Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | A consumer keeps an `IOptions<T>.Value` object and never sees a change | The guide; live options read `CurrentValue` |
| R2 | Replicas differ for up to the bound | The documented bound; a flag must be safe in both states |
| R3 | An override makes options not valid in a process with other validators | Candidate validation in the admin process (4.5); the guide |
| R4 | `ServicesStartConcurrently` reads before the migration | Missing table = empty; the next poll reads again |
| R5 | The friend assembly couples the package to one core version | Exact version dependency, as the provider packages |
| R6 | A host with many keys polls a larger table | 500 keys and 16 KB caps; one indexed read each interval |

## 17. Implementation notes (PR 1)

Where the code of PR 1 differs from this plan:

| Plan | Code | Why |
|---|---|---|
| Column `schema` (5) | `value_schema` | `SCHEMA` is a reserved word in T-SQL; the shared check constraint must work on all three databases without quotes |
| Key and short columns `text` on PostgreSQL (5) | `character varying(n)` | EF Core makes `varchar(n)` from the shared `HasMaxLength`; the service checks the same limits |
| `updated_at` from the database time (5) | `TimeProvider` of the host | The audit entry of the same transaction has the database time; the row time is for display only |
| Public types in `AdminKit.FeatureFlags` (2) | Public types in namespace `AdminKit`, `AddAdminKitFeatureFlagReader` in `Microsoft.Extensions.DependencyInjection` | The same as `AdminKit.Files` and `AddAdminKit`; one `using` for the host |
| `AdminFeatureFlagChange` as a record | A sealed class with an internal constructor | A small public API; rules only read it |
| The page shows `UseStrings<T>` texts (3.1) | `UseStrings<T>` comes with the page (PR 2) | No text is shown in PR 1 |

Tests first: the unit tests and the provider suite were written with the code in this PR, not as a
separate failing commit.

## 18. Implementation notes (PR 2)

Where the code of PR 2 differs from this plan:

| Plan | Code | Why |
|---|---|---|
| Change and reset dialogs (8) | Inline panels above the list (`role="alertdialog"`) | The shell has no dialog or snackbar provider; the Files page uses inline panels too |
| Snackbar after Save (8) | A success alert at the top of the page | No snackbar provider |
| `wwwroot/flags.css` (2) | No stylesheet | The shell loads only `adminkit.css`; layout uses the MudBlazor grid and utility classes |
| Reset of a key that is not declared (Q10, 7) | `ResetAsync` removes the row of an undeclared key (`flags.reset` audit, lock and version check); `SetAsync` still gives `NotFound` | PR 1 returned `NotFound`, so the page could not offer the Reset of Q10 |
| Step-up on the page (8) | The step-up link shows when an admin uses a control without an MFA session (the controls show before) | As the plan says; the check is `EnsurePermissionAsync(flags.manage)` on load, whose reason tells "no MFA" from "no permission" |
| The service writes through `FlagsWriter` | The service uses the internal `IFlagWriter` | A seam for the page tests, which need no database |
| Poller dispose | `FlagsPoller.DisposeAsync` can run twice | A host disposes the singleton and the hosted service; the second call threw (found by the host tests) |

## 19. Implementation notes (PR 3)

Where the code of PR 3 differs from this plan:

| Plan | Code | Why |
|---|---|---|
| The service creates, edits and deletes dynamic keys (3.4, 7) | `DynamicKeysService` makes create, edit schema, delete and the name check; `FlagsService` keeps list, set and reset (a set of a dynamic key too) | `FlagsService` was 280 lines; one class for each job |
| The rule and options checks are in `FlagsService` (6, 4.5) | `FlagChecks` runs them for a set, a reset, a create and a delete | The four paths share the same checks |
| The refresh after the commit is in the service | `FlagsPoller.ApplyCommittedAsync` | The poller has the logger and the lock for it; the three services call it |
| Dialogs for New key, Edit schema and Delete (8) | Inline panels (`FlagPanelView`), as in part 2; `FlagValueEditor`, `FlagSchemaFields` and `FlagDynamicSection` are public components (ADR-0010) | The shell has no dialog provider |
| JSON shown in `<pre>` (S6) | A text with `white-space: pre-wrap`, encoded by Razor | The same safety; MudBlazor text wraps long values |
| The poller ignores a dynamic row with the causes of 3.4 | Two more causes: `Shadows` (a declared key or the configuration shadows it) and `Conflicts` (it is the parent of another dynamic key: the parent is ignored, the children apply) | One key cannot be a value and a section, also for rows that were written to the table directly |
| The quota (3.4) | The total size is checked at create and when a value grows (a set of a dynamic key); the key count at create. A set that does not grow the value is always allowed. A schema change cannot grow the value, so it needs no check. The poller does not drop rows over the quota | A row over the quota can come only from a direct write, and it is still checked by schema and prefix. The checks use the fresh read that the writer checks again under the lock |
| Case-insensitive keys (3.1) | A dynamic row whose key differs only in case from another dynamic row gets the cause `Duplicate`; every row of the group is ignored and shown with Delete only | The key column is case-sensitive, `IConfiguration` is not; a direct write must not break the start, the poll or the page |
| A key that exists gives a name error (8) | The service gives `Invalid` ("A key with this name already exists."); `Conflict` is for a race (another row changed between the read and the write) | The page checks the name as the admin types and the service checks again |
| Integer and number fields are numeric (8) | Text fields with `inputmode` numeric or decimal and the invariant parse | A number input uses the culture of the browser; the stored form is invariant |
| `AdminFlagDefinition` has the common properties | New public base class `AdminFlagDefinitionBase` (`Description`, `Group`, `Public`) for the five definition types | One place for the properties that every type has |
| `Reset` for any key | `Reset` of a dynamic key gives `Invalid`; Delete is the way | A dynamic key has no lower value to go back to |
| JSON text in storage | Minified with the relaxed JSON encoder (non-ASCII characters stay as they are); the endpoint body uses the default encoder | A readable stored text; a safe body |

Tests first: as in PR 1 and PR 2, the unit tests and the suites were written with the code in this
PR, not as a separate failing commit.

## 20. Implementation notes (PR 4)

Where the code of PR 4 differs from this plan:

| Plan | Code | Why |
|---|---|---|
| Update `architecture.md` | The Feature flags section of `architecture.md` loses "in progress" and the "not packed" text; its text is the same as after PR 3 | Parts 1 to 3 already changed it |
| `PublicAPI` files | No change in PR 4: it adds no public member. The release commit moves `Unshipped` to `Shipped` | The public API was complete after PR 3 |
| Packed style test | `PackagedFlagsTests` builds a host from the packed packages, changes a declared key, makes a dynamic key and reads `/remote-config` (and its 304). The sign-in and style helpers of `PackagedFilesTests` moved to `PackagedBrowser` | Both packed tests need them |
| The sample uses the module | `SampleFlags.cs` declares the keys; `Program.cs` adds `AddFeatureFlags` before `AddAdminFiles` (the Files builder is not an `AdminKitBuilder`) and opens `/remote-config` with `AllowAnonymous()` | The sample has no client sign-in |

## Revision log

| Round | Change |
|---|---|
| 2 | Owner: dynamic keys (3.4, 5, 7, 8, 9, 10, 14, 15, Q15 to Q18) |
| 2 | Review 1: fresh read, `AdminLock.FeatureFlags` and the version set check against write skew (7, FF26) |
| 2 | Review 2: `AddLiveOptions<T>(sectionPath)` and the candidate binding with its limits (4.5) |
| 2 | Review 3: the poller applies all declared checks, not only the parse (4.3, FF27) |
| 2 | Review 4: `IsPackable=false` until PR 4; PR 4 changes the release count in the same commit (2, 15) |
| 2 | Review 5: one 5 second budget for pool wait, open and query; the bound includes it (4.3, 4.4, FF28) |
| 2 | Review notes: whole-word secret check (3.3, FF29); `LaterSources` and the test host ways out (3.3, FF30); RS0041 and the `AGENTS.md` list (2) |
| 2 | ADR-0014 ACCEPTED (no blocking item) |
