# Feature flags module

`AdminKit.FeatureFlags` lets an admin turn a feature on or off without a deploy. The host declares
each key in code; only a declared key can change. Plan: [plans/feature-flags.md](plans/feature-flags.md).
Decision: [ADR-0014](adr/0014-feature-flags-module.md).

> **Status.** The package is not published yet (part 4 of #95 packs it). This guide covers bool
> flags and the page. String, integer, number and JSON values, dynamic keys and the client endpoint
> come in part 3.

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

## Permissions

| Permission | Allows | Default roles |
|---|---|---|
| `flags.view` | Open the page and read the values | Admin |
| `flags.manage` | Change and reset a value. Needs a session with MFA | None (SuperAdmin and custom roles) |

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

- **Change.** Press Change, set the switch, write a reason (1 to 1,000 characters) and press Save.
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
never declare a setting that protects the system (for example "MFA required"). A flag that decides a
service registration needs a restart and is a bad candidate.
