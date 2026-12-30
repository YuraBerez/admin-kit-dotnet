# Feature flags module

`AdminKit.FeatureFlags` lets an admin turn a feature on or off without a deploy. The host declares
each key in code; only a declared key can change. Plan: [plans/feature-flags.md](plans/feature-flags.md).
Decision: [ADR-0014](adr/0014-feature-flags-module.md).

> **Status.** The package ships from version 0.5.0. The sample host
> [`samples/AdminKit.Sample`](../samples/AdminKit.Sample) (`SampleFlags.cs` and `Program.cs`) uses the
> module with declared keys, dynamic keys, `AddLiveOptions` and the client endpoint.

## Install

```bash
dotnet add package AdminKit.FeatureFlags
```

Use the same version as `AdminKit` and the provider package (`AdminKit.PostgreSql`,
`AdminKit.SqlServer` or `AdminKit.Sqlite`). `AdminKit.FeatureFlags` needs exactly the same version of
`AdminKit`, because it uses internal types of the core. Run `admin-kit migrate` (or set
`ApplyMigrationsOnStart`) once after the update: the version 0.5.0 adds the table
`feature_flag_overrides` (a new table only; no existing row changes). A host that grants the runtime
role by hand must grant the new table too; `admin-kit migrate --grant-to` does it.

## Add the module

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddFeatureFlags(builder.Configuration, f => f
        .AddFlag("Checkout:NewFlow", d => { d.Description = "New checkout pages"; d.Group = "Checkout"; })
        .AddFlag("Search:Suggestions", d => d.Default = true)
        .Requires("Checkout:NewFlow", "Search:Suggestions"));
```

Add the flags source last, after every other configuration source (the call adds it). A source
that sets a declared key after it stops the start, because an override could never win.

A change applies in every process within `ReloadInterval` plus 5 seconds (35 seconds with the
defaults). For that time two processes can show different values.

The builder has three settings:

| Setting | Default | Meaning |
|---|---|---|
| `ReloadInterval` | 30 seconds | How often each process reads the table (5 seconds to 10 minutes). The read has a budget of 5 seconds |
| `RequireInitialLoad` | `false` | `true` stops the start when the first read fails. `false` starts with the values of the configuration and applies the overrides at the first good read |
| `LaterSources` | `Fail` | What the start does when a configuration source after the flags source sets a declared key. See [Later sources and test hosts](#later-sources-and-test-hosts) |

Declare every key in one place (a static method that takes the builder), so the web host and a
worker use the same declarations:

```csharp
static class Flags
{
    public static void Declare(AdminFeatureFlagsBuilder f) => f
        .AddFlag("Checkout:NewFlow")
        .AddString("Banner:Text", d => d.Public = true);
}

builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddFeatureFlags(builder.Configuration, Flags.Declare);
```

Read a value like any configuration value: `configuration["Checkout:NewFlow"]`, or
`configuration.GetValue<bool>("Checkout:NewFlow")`. The code `Default` is not put into
`IConfiguration`; a key with no value reads as `null`.

## Value types

```csharp
.AddFeatureFlags(builder.Configuration, f => f
    .AddFlag("Checkout:NewFlow")
    .AddString("Banner:Text", d => { d.MaxLength = 200; d.Pattern = "^[^<>]*$"; d.Public = true; })
    .AddInteger("Search:PageSize", d => { d.Min = 10; d.Max = 100; d.Default = 20; })
    .AddNumber("Pricing:Discount", d => { d.Min = 0m; d.Max = 0.5m; })
    .AddJson("Home:Sections", d => { d.MaxBytes = 4096; d.Public = true; d.Validate = e => e.ValueKind == JsonValueKind.Array ? null : "Use an array."; }));
```

| Type | Method | Stored text | Checks |
|---|---|---|---|
| Bool | `AddFlag` | `true` or `false` | `true` or `false` |
| String | `AddString` | the text | `MaxLength` (default 1,000), an optional `Pattern` (100 ms for a match), no control character except tab and line feed |
| Integer | `AddInteger` | a `long` in the invariant format | `Min`, `Max` |
| Number | `AddNumber` | a `decimal` in the invariant format, no exponent, no trailing zero | `Min`, `Max`; no NaN, no infinity |
| JSON | `AddJson` | the JSON with no white space | valid JSON, at most 32 levels, `MaxBytes`, an optional `Validate` that returns an error text or null |

- No value is larger than 16 KB as UTF-8. A start problem (a limit out of range, a default that
  the declaration does not accept, a pattern that is not a regular expression) stops the start.
- The editors always use the invariant format (a dot for the decimal point), whatever the culture
  of the admin.
- **JSON is one value.** The host reads it as one string at the key, for example
  `JsonSerializer.Deserialize<Section[]>(configuration["Home:Sections"]!)`. AdminKit does not split
  it into child keys, because an override could not remove the child keys of a lower source. Write the
  default in appsettings as one string too; a JSON key with child keys in the configuration stops
  the start.
- The code `Default` is shown on the page and is given by the client endpoint. It is not put into
  `IConfiguration`: keep the default of the host in its options class.
- `AddLiveOptions<T>(section)` checks a change of any type against the validators of `T`.

## Permissions

| Permission | Allows | Default roles |
|---|---|---|
| `flags.view` | Open the page and read the values | Admin |
| `flags.manage` | Change and reset a value; make, change and delete dynamic keys. Needs a session with MFA | None (SuperAdmin and custom roles) |

The menu item "Feature flags" is in the group Administration and shows only with `flags.view`.

## The page

Open `/flags` in the admin. The list shows each declared key with its value and the source of the
value:

| Source | Meaning |
|---|---|
| Override | An admin set the value on this page |
| Configuration | The value comes from the configuration (appsettings, environment, Key Vault) |
| Code default | The `Default` of the declaration; it is not put into the configuration |
| Not set | No value. A bool flag that is not set reads as false |

- **Change.** Press Change, set the value (a switch for a flag, a field for the other types, with its error under the field), write a reason (1 to 1,000 characters) and press Save.
  A rule error (`Requires`, `RequiresConfiguration`, your own rule) refuses the change and blocks
  Save until you change the value. A rule warning needs the "I understand" check box. If another
  admin changed the key first, the page loads the row again, says so, and keeps your text.
- **Reset.** Reset removes the override. The panel shows the value after the reset.
- **Ignored rows.** A stored value that the declaration does not accept (the type changed, or the
  value is not valid now) is ignored by the application. The row says "Ignored" with the cause;
  you can only reset it.
- **Keys that are not declared.** The section "Overrides of keys that are not declared" lists rows
  of keys that no declaration names. You can only reset them.
- **View only.** An admin with `flags.view` and no `flags.manage` sees no control. An admin with
  `flags.manage` and no MFA session sees the controls; using one opens the link to the step-up page.
- **Database not readable.** The page shows the configuration values and turns Change and Reset off.

Every change writes one audit entry (`flags.set` or `flags.reset`, target type `feature_flag`) with
the old value, the new value and the reason, in the same transaction as the row.

## Dynamic keys

A dynamic key is made by an admin on the page, at runtime, with no deploy. It is remote config
first: the server can read it too, under its own prefix. A declared key is in code; a dynamic key
is data. Turn them on:

```csharp
f.AllowDynamicKeys(d => { d.Prefix = "RemoteConfig"; d.MaxKeys = 200; d.MaxTotalBytes = 1024 * 1024; });
```

- **Off by default.** `Prefix` is 1 to 3 segments (default `RemoteConfig`), `MaxKeys` is 1 to 1,000
  (default 200) and `MaxTotalBytes` is 64 KB to 4 MB (default 1 MB). The prefix must not be a
  declared key, or a parent or a child of one.
- **Full key.** `<Prefix>:<name>`. The page shows the name; `configuration["RemoteConfig:Promo:Text"]`
  and the client endpoint use the full key. A name is 1 to 4 parts of letters, digits and `_` (each
  starts with a letter), at most 100 characters, with no secret-like word, and unique without regard to
  case.
- **Create.** "New key" opens a panel: name, type (fixed after the create), the limits of the type,
  a description, the Public switch, the first value and a reason. Name errors show as the admin
  types. The limit of the quota turns "New key" off.
- **Edit.** "Change" sets the value (as for a declared key, against the schema of the key). "Edit
  schema" changes the description, the Public switch and the limits; a limit that the current value
  does not pass is refused. The type cannot change. There is no rename: delete the key and create
  it again. A client that reads the old name gets no value, so a rename would fail with no error.
- **Delete.** The panel shows the current value, and for a public key says that clients get no
  value after the delete.
- **A dynamic key never shadows the configuration.** A create is refused when a configuration source
  (appsettings, environment, Key Vault) has a value or a child at the full key, or a value at a parent
  of it, and when another dynamic key is its parent or child (one key cannot be a value and a
  section). If a later deploy adds the same key to the configuration, the dynamic row is ignored
  ("Ignored (shadows configuration)", Delete only) and the value of the deploy applies. A dynamic row
  outside the prefix never enters the configuration.
- **Audit.** `flags.create`, `flags.schema` and `flags.delete`, with the value and the schema, in the
  same transaction as the row. A change of the value is `flags.set`.
- A worker that uses `AddAdminKitFeatureFlagReader` needs the same `AllowDynamicKeys` prefix.

## Over MCP

With `AdminKit.Mcp` in the host, an AI agent can list the flags and, when the host opts in with
`FeatureFlags.AllowWrites`, preview, set and reset an override through the same `FlagsService` as the
page: the permission checks, the reason, the version, the rules, the options checks and the audit
entry (with `via = mcp`) are the same. The tools are listed in [docs/mcp.md](mcp.md#feature-flag-tools).

A rule (`IAdminFeatureFlagRule`) and a live options validator can run in a preview, on a list and on a
write. Write them free of side effects: no write, no network call, no state. The result of a tool has
only codes and counts, never the text of a rule or a validator.

## Client endpoint

```csharp
app.MapAdminKitRemoteConfig("/remote-config");                    // the host policy: authorization is required
app.MapAdminKitRemoteConfig("/remote-config").AllowAnonymous();   // explicit opt-out
```

Use `AllowAnonymous()` only when every public key may be read by anyone. The sample opens the endpoint because it has no client sign-in.

`GET` gives the keys that the host marked public (declared keys with `Public = true`, dynamic keys with
the Public switch) by their full keys:

```json
{ "values": { "Banner:Text": "Hello", "Search:PageSize": 20, "Home:Sections": [ { "title": "A" } ] } }
```

- Bool, integer and number values are JSON values; a JSON value is embedded as JSON. A key with no
  value, or with a value that does not parse, is left out.
- No description, source, admin or time goes out.
- The response has an `ETag` (SHA-256 of the body). A request with the same `If-None-Match` gets 304.
  `Cache-Control` is `no-cache`, so a client asks again each time and the 304 saves the body.
- The endpoint is not under the admin path and does not use the admin cookie. It needs authorization
  by default, as every client endpoint does. To open it, call `AllowAnonymous()`; set your own policy
  and rate limit the same way.
- The values are those of the `IConfiguration` of the process, so a change applies within the bound
  above.
- Mark a key public only when every caller of the endpoint may read it.

## Live options

`AddLiveOptions<T>(sectionPath)` makes `IOptions<T>` show the current value, so a class that injects
`IOptions<T>` sees a change with no restart and no change in its code:

```csharp
builder.Services.AddOptions<CheckoutOptions>().BindConfiguration("Checkout");
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddFeatureFlags(builder.Configuration, f => f
        .AddFlag("Checkout:NewFlow")
        .AddInteger("Checkout:MaxItems", d => { d.Min = 1; d.Max = 100; })
        .AddLiveOptions<CheckoutOptions>("Checkout"));
```

- The host binds the options to the same path (`BindConfiguration` or `Configure<T>(section)`).
- A consumer must read `IOptions<T>.Value` at each use and must not keep the object in a field.
- Before a change of a key in the section is saved, AdminKit binds a new `T` with the new value and
  runs every `IValidateOptions<T>` (data annotations and `Validate(...)` too). A failure refuses the
  change with the messages of the validators.
- Limits: only the default (unnamed) options are checked; `Configure` and `PostConfigure` delegates
  are not replayed, so a validator that depends on them can pass here and fail later; a type that is
  bound to another path than `sectionPath` gets the wrong check. The check runs in the admin
  process only. A worker with other validators is the host's job.

## A second process (worker reader)

A worker or a second web host that has no admin reads the same values with
`AddAdminKitFeatureFlagReader`:

```csharp
// Worker Program.cs: no admin pages, no sign-in, no writes.
builder.Services.AddAdminKitFeatureFlagReader(
    builder.Configuration,
    o => o.UsePostgreSql(connectionString),
    Flags.Declare);
```

- It registers the data access, the configuration source, the poller and the live options. It adds no
  module, no page and no audit, and it never writes.
- Use the same declarations (`Flags.Declare`) as the web host, including `AllowDynamicKeys`. The same
  declarations give the same filter, so both processes apply the same rows.
- Call it in a container that has no `AddAdminKit`; it throws `InvalidOperationException` when AdminKit or
  the flags module is already added. The web host uses `AddFeatureFlags`.
- The reader needs only `SELECT` on the table `feature_flag_overrides` (schema `admin`; SQLite:
  `admin_feature_flag_overrides`). Example for a read-only PostgreSQL user:

  ```sql
  GRANT USAGE ON SCHEMA admin TO worker_reader;
  GRANT SELECT ON admin.feature_flag_overrides TO worker_reader;
  ```

  On SQL Server: `GRANT SELECT ON admin.feature_flag_overrides TO worker_reader;`.
- The worker applies a change within the same bound as the web host.

## Later sources and test hosts

The flags source must be the last configuration source. A source that comes after it and sets a
declared key stops the start, because an override of that key could never win. The message names the
key and the provider type. Add `AddFeatureFlags` after Key Vault and other remote sources. To turn
this one check into a start warning, set `LaterSources = AdminFeatureFlagLaterSources.Warn`.

A `WebApplicationFactory` host adds the sources of `ConfigureAppConfiguration` after the sources of
`Program.cs`, so after the flags source. If such a source sets a declared key, the start fails. Three
ways out:

1. Set the value in the test as an override, through the module (the service or a row in the table),
   as production does.
2. Set only keys that are not declared.
3. Let the test host warn instead of fail:
   `f.LaterSources = builder.Environment.IsEnvironment("Testing") ? AdminFeatureFlagLaterSources.Warn : AdminFeatureFlagLaterSources.Fail;`

The AdminKit test host uses ways 1 and 3.

## Test your flags

A host can test its declarations and its rules without reflection and without a database. Two services
come from DI:

- `IAdminFeatureFlagCatalog` is a read-only list of the declared flags: `Flags` (key, `ValueType`,
  `IsPublic`, description, group, `DefaultValue`), `Find(key)`, `LiveOptionsTypes` and `DynamicKeys`
  (prefix and quotas, or null). The worker reader (`AddAdminKitFeatureFlagReader`) has the catalog too.
- `IAdminFeatureFlagRuleEvaluator` runs `Requires`, `RequiresConfiguration` and your
  `IAdminFeatureFlagRule` classes on a proposed change, as the admin page does. It writes nothing. It
  is in the web host (`AddFeatureFlags`) only, because a worker never changes a flag.

`EvaluateAsync(key, value, configuration)` gives the answer that the admin page gives for the same change.
It runs the same checks: first the validators of the live options types that the key touches, then the
rules. `value` is the new override as text (null removes the override). `configuration` is the
`IConfigurationRoot` of the host or of a test; its values below the flags source give the value of every
key, and no other override is set. The result has `Errors` (the change is refused), `Warnings` (the admin
must confirm) and `IsAllowed`. Like the page, `Errors` has only the errors that the change introduces: an
error that the state already has does not block the change. A value that is not valid for the type is an
error. A key that is neither declared nor under the dynamic prefix throws `ArgumentException`.

Do not implement these interfaces in the host: members may be added in a minor version. Use the
services from DI, or a substitute from your test library.

```csharp
public sealed class FlagTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public void Checkout_flags_are_public_booleans()
    {
        var catalog = factory.Services.GetRequiredService<IAdminFeatureFlagCatalog>();

        var flag = catalog.Find("Checkout:NewFlow");

        Assert.NotNull(flag);
        Assert.Equal(AdminFeatureFlagValueType.Bool, flag.ValueType);
        Assert.True(flag.IsPublic);
    }

    [Fact]
    public async Task The_new_flow_needs_suggestions()
    {
        var evaluator = factory.Services.GetRequiredService<IAdminFeatureFlagRuleEvaluator>();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Search:Suggestions"] = "false" })
            .Build();

        var result = await evaluator.EvaluateAsync("Checkout:NewFlow", "true", configuration);

        Assert.False(result.IsAllowed);
        Assert.Contains("Checkout:NewFlow needs Search:Suggestions to be on.", result.Errors);
    }
}
```

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| The start stops with `OptionsValidationException` and a list of problems | A declaration is wrong: a key that looks like a secret, a duplicate key, a limit out of range, a default that the declaration does not accept, a rule that names an unknown key, or a source after the flags source. Fix each line of the message |
| The start names a "provider after the flags source" | Move `AddFeatureFlags` after that source, or set `LaterSources = Warn` for a test host |
| The page says the database cannot be read | The migration did not run, or the runtime user has no `SELECT` on `feature_flag_overrides`. Run `admin-kit migrate` and grant the table. The page still shows the configuration values and turns Change and Reset off |
| A change does not show in another process | It applies within `ReloadInterval` plus 5 seconds. A worker needs `AddAdminKitFeatureFlagReader` with the same declarations. Check the log for "the overrides cannot be read" |
| The log says "these override rows are ignored" | A row has another type, or a value that the declaration does not accept now, or a dynamic key that is outside the prefix, shadowed by the configuration or a duplicate. The page shows the cause; Reset or Delete the row |
| A flag does not turn on | A `Requires` rule or your own rule refuses the change; the panel shows the error. Turn on the required key first |
| `IOptions<T>` does not change | Add `AddLiveOptions<T>(section)`, bind `T` to the same section, and read `Value` at each use |
| A dynamic key cannot be made | The name is taken (also in another case), a configuration source already has the key or a parent or child of it, a quota is full (`MaxKeys`, `MaxTotalBytes`), or the name has a secret-like word |
| `/remote-config` gives 401 | The endpoint needs authorization by default. Sign in with the policy of your host first. Use `AllowAnonymous()` only when every public key may be read by anyone; the sample opens the endpoint because it has no client sign-in |
| `/remote-config` has no value for a key | The key is not `Public`, has no value, or its stored value does not parse (the log names the key) |
| A user cannot see or change a key | `flags.view` shows the page; `flags.manage` changes values and needs a session with MFA |

## Text of the page

`Description` and `Group` of a declaration are plain texts. To localize them, give the builder the
marker type of your resource files; a text that is a key of those resources shows translated, and any
other text shows as it is:

```csharp
.AddFeatureFlags(builder.Configuration, f => f
    .UseStrings<SharedResources>()
    .AddFlag("Checkout:NewFlow", d => d.Description = "FlagCheckoutDescription"));
```

The texts of the page itself (`FlagsStrings.resx`) are English.

## What not to declare

Never declare a secret (a key with `Password`, `Secret`, `ApiKey`, ... in it stops the start), and
never mark a key `Public` that not every caller may read, and never declare a setting that protects the system (for example "MFA required"). A flag that decides a
service registration needs a restart and is a bad candidate.
