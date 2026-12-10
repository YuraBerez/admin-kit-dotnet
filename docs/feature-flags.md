# Feature flags module

`AdminKit.FeatureFlags` lets an admin turn a feature on or off without a deploy. The host declares
each key in code; only a declared key can change. Plan: [plans/feature-flags.md](plans/feature-flags.md).
Decision: [ADR-0014](adr/0014-feature-flags-module.md).

> **Status.** The package is not published yet (part 4 of #95 packs it). This guide covers the
> value types, the page, dynamic keys and the client endpoint.

## Add the module

```csharp
builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString))
    .AddFeatureFlags(builder.Configuration, f => f
        .AddFlag("Checkout:NewFlow", d => { d.Description = "New checkout pages"; d.Group = "Checkout"; })
        .AddFlag("Search:Suggestions", d => d.Default = true)
        .Requires("Checkout:NewFlow", "Search:Suggestions"));
```

Add the flags source last, after every other configuration source (the call adds it). A source
that sets a declared key after it stops the start, because an override could never win.

A change applies in every process within `ReloadInterval` plus 5 seconds (35 seconds with the
defaults). For that time two processes can show different values.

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

## Client endpoint

```csharp
app.MapAdminKitRemoteConfig("/remote-config");                    // the host policy: authorization is required
app.MapAdminKitRemoteConfig("/remote-config").AllowAnonymous();   // explicit opt-out
```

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
