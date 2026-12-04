# Implementation plan: module API (#7)

- Issue: #7 (Module API: `IAdminModule` extension points)
- Status: APPROVED (plan review round 2, one 🟠 text fix in round 3). All findings are fixed in
  this text; Q1 to Q9 are decisions (section 14). No code yet.
- Fixed decisions: ADR-0001 to ADR-0010 (ADR-0006 is the module API), `docs/architecture.md`
  (sections "Module API", "Pages and routes", "Cross-cutting services", "Later: client endpoints
  and segments", "Security model", "Extension and versioning policy"), the core plan
  ([core-shell.md](core-shell.md)), the auth plan ([admin-auth.md](admin-auth.md)), the
  permissions plan ([permissions.md](permissions.md)) and the audit plan ([audit.md](audit.md)).
  This plan builds on the merged permission registry (`AdminPermissionRegistry`,
  `AdminPermissionDefinition`), the page scanner (`AdminPageScanner`), the evaluator, the internal
  menu registry (`AdminMenu`), the after-commit callback of the unit of work and the test hook
  `AdminKitTestModule`. It uses `IAdminAuditLog` of #6 (`WriteAroundAsync` with the result-aware
  overload that #6 PR 2 adds, section 5). Where
  this plan adds a detail that the documents do not give, it says so.

## 1. Scope

The rule of ADR-0006: built-in modules prove that the 0.1 API is complete, and an extension point
without a user is not shipped. So each extension point below names its first user.

| In #7 (0.1) | First user |
|---|---|
| `IAdminModule`, `IAdminModuleBuilder`; `AddAdminKit(...)` returns `AdminKitBuilder` with `AddModule<T>()` and `AddModule(instance)` | Every module |
| Permissions (`AddPermission`), written to the merged registry | roles, admins, settings (#5), audit (#6), users (#8) |
| Pages (`AddPages(assembly)`): the router, `MapRazorComponents` and the page scan read one list | Test module; host modules; StoreBilling (#12) |
| Menu items and menu groups | Every built-in page with a menu entry |
| Module strings (`UseStrings<TResources>()`) for titles and descriptions | Every module (UI text rule) |
| Actions on app users (`AddAction<AdminUserRef>`), row and bulk, and the action runner | Users module (#8): block, unblock, reset password. Change email is not an action: it needs an input, so #8 makes it a dialog (section 5) |
| User-detail tabs (`AddUserTab<T>`) and the tab host component that #8 places | Audit module: "History" tab; StoreBilling (#12): subscriptions tab |
| Dashboard widgets (`AddDashboardWidget<T>`) | Audit module: "Recent admin activity" widget |
| Built-in modules as `IAdminModule` implementations; the test hook removed | roles, admins, settings, audit; users (#8) |
| Start validation of every module rule (section 6) | |
| Module guide (in `docs/`): rules for authors, the trust model, the version policy | |

| Not in #7 | Why, and the owner |
|---|---|
| Actions on host entities (`AddAction<TEntity>` for a registered entity) | No 0.1 user. The generic method is ready; #14 (0.4) adds entity targets |
| Admin endpoints (`MapAdminEndpoints`) | No 0.1 user (Q2). The internal test hook `AdminKitTestEndpoints` stays for the tests. First user: an export or a download (#14 CSV export, or audit export) |
| Public event bus (`IAdminEvent`, `IAdminEventBus`, `AddEventHandler`) | No 0.1 consumer (Q1). Follow-up issue #38. The internal after-commit callback and `AdminPermissionsChanged` stay. First consumer: #12 or #15 |
| An action mode that runs in `IAdminUnitOfWork` (an "admin transaction" mode) | No 0.1 user (Q9): a module `DbContext` has no public way to join the unit of work, and #12 keeps its data in StoreBilling. Every 0.1 action is a host call |
| Action inputs other than the reason (for example a new email) | A form is a dialog of the module that calls a checked service (section 5) |
| Client endpoints and user segments | ADR-0006 and the architecture moved them to #15, with the durable outbox |
| A public action runner (to run an action from a module's own page) | No 0.1 user (Q5). Comes with #14 |
| `IAdminUserStore`, the user pages, the user detail page | #8. #7 gives `AdminUserRef`, the action runner and the tab host |
| The sample custom module in the sample host | #10 (Q6). #7 converts the test module to a real module |
| Run-time plugins, module enable or disable at run time | Non-goal (ADR-0006) |

Order: #7 starts after #5 (merged) and needs #6 for the actions. **Dependency:** PR 3 of this
plan needs #6 PR 2 with the result-aware `WriteAroundAsync` overload (section 5). PR 1 and PR 2
do not need #6. #8 starts after #7 PR 3. The audit module
(#6 PR 3) and #7 PR 1 are parallel; the PR that merges second converts the audit page
registration to a module (same rule as permissions Q7).

## 2. Concepts

```text
AddAdminKit(o => ...).AddModule<SupportModule>()
   │  built-in modules first (fixed order), then host modules (call order)
   ▼
module.Configure(builder)            exactly once per module, at its AddModule call
   │  builder records definitions; builder.Services = host services
   ▼
AdminModuleCatalog (frozen)          permissions · page assemblies · menu · tabs · widgets · actions
   │  built with the registry when the container builds the singleton
   ▼
AdminModuleValidator                 every problem in one OptionsValidationException at start
   ▼
read by: router + MapRazorComponents (page assemblies) · AdminNavMenu (menu)
         · dashboard (widgets) · AdminUserTabs (tabs, #8 places it) · action runner (actions)
         · evaluator (permissions)
```

- A module is a set of definitions plus services. It has no run-time object of its own: AdminKit
  never calls the module instance after `Configure`.
- Every definition is data that AdminKit checks at start. No extension point gives a module a
  hook into the request pipeline, the router or the evaluator.
- One evaluator decides every check (permissions plan, section 4). Section 8 lists where each
  extension point calls it.

## 3. Public API

Every member gets XML docs and a `PublicAPI.Unshipped.txt` line.

### AdminKit.Abstractions

The project already has the framework reference `Microsoft.AspNetCore.App`, so `IComponent`,
`IServiceCollection` and `Assembly` are available. No new dependency (ADR-0008).

```csharp
namespace AdminKit;

/// A module: permissions, pages, menu entries, actions and UI parts. Register it with
/// AddAdminKit(...).AddModule<T>(). AdminKit calls Configure once, in that call, and never again.
/// New extension points are added to IAdminModuleBuilder, never here (ADR-0006).
public interface IAdminModule
{
    /// Lowercase, unique: ^[a-z][a-z0-9_]*$, at most 50 characters. The first segment of every
    /// permission, action and menu group of the module, and the first route segment of its pages.
    string Id { get; }

    /// Resource key in the module strings (UseStrings), or plain text. Shown in the role editor.
    string DisplayName { get; }

    void Configure(IAdminModuleBuilder module);
}

/// Records the definitions of one module. Only AdminKit implements it; modules do not.
/// A call after Configure returned throws InvalidOperationException.
public interface IAdminModuleBuilder
{
    /// The module ID.
    string ModuleId { get; }

    /// The host's services. The module adds its own services here.
    IServiceCollection Services { get; }

    /// Titles and descriptions of this module are keys of IStringLocalizer<TResources>.
    /// Without this call they show as they are.
    IAdminModuleBuilder UseStrings<TResources>();

    /// name: <module>[.<scope>].<action>. grantTo: the built-in roles that get it (SuperAdmin
    /// gets every permission). sensitive: needs an MFA session.
    IAdminModuleBuilder AddPermission(string name, string description,
        AdminBuiltInRoles grantTo, bool sensitive = false);

    /// Adds the routable components of the assembly to the admin router. The assembly holds
    /// admin pages only: every routable component needs [AdminPermission], and every route
    /// starts with "/<module id>".
    IAdminModuleBuilder AddPages(Assembly assembly);

    /// A menu group. id: "<module id>" or "<module id>.<name>". Items of any module can join it.
    IAdminModuleBuilder AddMenuGroup(string id, string title, string? icon = null, int order = 0);

    /// A menu entry for a page of this module. The link is the page's route without
    /// parameters; the permission is the page's [AdminPermission].
    IAdminModuleBuilder AddMenuItem<TPage>(string title, string? group = null,
        string? icon = null, int order = 0) where TPage : IComponent;

    /// An action on a target. 0.1 supports TTarget = AdminUserRef only; other types fail the
    /// start (entity targets come with entity CRUD).
    IAdminModuleBuilder AddAction<TTarget>(AdminActionDefinition<TTarget> action)
        where TTarget : notnull;

    /// A tab on the user detail page. TComponent has a parameter "User" of type AdminUserRef.
    /// userType: null for every user type.
    IAdminModuleBuilder AddUserTab<TComponent>(string title, string permission,
        string? userType = null, int order = 0) where TComponent : IComponent;

    /// A widget on the dashboard.
    IAdminModuleBuilder AddDashboardWidget<TComponent>(string title, string permission,
        int order = 0) where TComponent : IComponent;
}

/// An app user: the user type key of its store (#8) and the user ID in that store.
public sealed record AdminUserRef(string UserType, string UserId);

/// Where the action shows and runs. The runner refuses a run outside the scope.
[Flags]
public enum AdminActionScope { Row = 1, Bulk = 2, RowAndBulk = Row | Bulk }

/// An action: a call to host code (or an external system) with an optional reason as its only
/// input. The runner writes "attempted", runs it outside the AdminKit transaction, then writes
/// "succeeded" or "failed" from the result. A class with init properties (not a positional
/// record), so a later version can add an optional property without a break.
public sealed class AdminActionDefinition<TTarget> where TTarget : notnull
{
    /// "<module id>.<...>.<verb>", 2 to 4 segments, at most 100 characters. Unique. It is also
    /// the audit action name.
    public required string Id { get; init; }
    public required string Title { get; init; }          // module strings key or text
    public required string Permission { get; init; }     // registered permission
    public required Func<AdminActionContext<TTarget>, CancellationToken, Task<AdminActionResult>>
        RunAsync { get; init; }

    public AdminActionScope Scope { get; init; } = AdminActionScope.Row;
    public bool RequiresConfirmation { get; init; }
    public bool RequiresReason { get; init; }
    public string? UserType { get; init; }               // AdminUserRef targets: null = every type
    public int Order { get; init; }
}

public sealed class AdminActionContext<TTarget> where TTarget : notnull
{
    public TTarget Target { get; }
    public string? Reason { get; }                       // trimmed; null when not required and empty
    public AdminActor Actor { get; }
    public IServiceProvider Services { get; }            // the scope of the circuit or request
}

public sealed class AdminActionResult
{
    public bool Succeeded { get; }
    public string? Message { get; }                      // module strings key or text, shown to the admin
    public object? Before { get; }                       // audit snapshots, taken by the action
    public object? After { get; }                        // after its call; redacted by #6

    public static AdminActionResult Success(object? before = null, object? after = null,
        string? message = null);
    public static AdminActionResult Failure(string message, object? before = null);
}
```

`AdminActionResult` and `AdminActionContext<T>` are classes with factory methods and
get-only properties, for the same reason as the definition: a later version adds members
without a break. The constructor of `AdminActionContext<T>` is internal (only the runner makes
it).

### AdminKit

```csharp
namespace Microsoft.Extensions.DependencyInjection;
public static class AdminKitServiceCollectionExtensions
{
    /// Changed return type (unshipped, so no break): the builder, not IServiceCollection.
    public static AdminKitBuilder AddAdminKit(this IServiceCollection services,
        Action<AdminKitOptions> configure);
}

namespace AdminKit;

/// Returned by AddAdminKit. Packages add extension methods to it, for example
/// builder.AddStoreBilling(b => ...), as authentication handlers extend AuthenticationBuilder.
public sealed class AdminKitBuilder
{
    /// The host's services.
    public IServiceCollection Services { get; }

    /// Registers a module and calls its Configure at once. The type has a public
    /// parameterless constructor.
    public AdminKitBuilder AddModule<TModule>() where TModule : class, IAdminModule, new();

    /// Registers a module instance (a package with settings) and calls its Configure at once.
    public AdminKitBuilder AddModule(IAdminModule module);
}
```

The host code becomes:

```csharp
builder.Services.AddAdminKit(o => { o.UseNpgsql(...); o.AddRole("Support", ...); })
    .AddModule<SupportModule>();
```

Not public: the builder implementation, `AdminModuleCatalog`, the validator, the action runner,
the action bar and dialog, the tab host (`AdminUserTabs`, placed by #8 in the `AdminKit`
assembly), the dashboard widget host, the built-in module classes, and the internal member that
marks a permission `SuperAdminOnly`.

Changes to the architecture sketch:

| Sketch | Plan | Why |
|---|---|---|
| `AddPermission(..., grantTo = AdminBuiltInRoles.Admin, ...)` | `grantTo` has no default | A module author decides; no silent grant to Admin (Q3) |
| `o.AddModule<T>()` on the options; packages extend the options (`o.AddStoreBilling(...)`) | `AddAdminKit` returns `AdminKitBuilder`; `AddModule` and package extensions are on the builder | `Configure` adds services, so it must run before the container is built and exactly once; the lazy options pipeline cannot do that (review 🟠) |
| `AdminActionDefinition<TTarget>` positional record | Class with `required` and `init` members, host-call mode only, no availability callback | Optional members can be added without a break (section 9); no 0.1 user for the other mode (Q9) |
| `MapAdminEndpoints`, `AddEventHandler`, `IAdminEvent`, `IAdminEventBus`, `UserBlocked` | Not in 0.1 | No 0.1 user (Q1, Q2) |
| `AddMenuItem<TPage>(title, group, icon, order)` with a free group text | Groups are registered (`AddMenuGroup`) with an ID | A group title needs one owner for its string and its order |
| No module strings | `UseStrings<TResources>()` | UI text rule: every module string in resources |
| `ModuleId` not on the builder | `ModuleId` on the builder | Helpers (for example `builder.AddStoreBilling(...)`) build names from it |
| `o.AddUserStore<TStore>()` on the options (architecture sketch) | `AdminKitBuilder.AddUserStore(key, ...)`, added by #8 | The built-in `users` module is configured inside `AddAdminKit`, and `configure` runs only in the lazy options pipeline, so the module cannot read stores from the options (section 4) |

## 4. Registration and lifetimes

### `AddModule` and `Configure`

- `AddAdminKit` registers the core, configures the built-in modules and returns an
  `AdminKitBuilder`. The options pipeline keeps `Configure(configure)` as it is; the options have
  no module member, so `configure` runs only in the pipeline and has no module side effects.
- `builder.AddModule<T>()` creates the instance at once (`new T()`) and calls its `Configure` at
  once, exactly one time. `AddModule(instance)` does the same for an instance. A module gets no DI
  in its constructor: the container does not exist yet. `Configure` adds its services to
  `builder.Services` before the container is built.
- A package extends the builder (`public static AdminKitBuilder AddStoreBilling(this
  AdminKitBuilder b, ...)`). A package that adds a module through
  `services.Configure<AdminKitOptions>` is not possible, because the options have no module member.
- Order: the built-in modules first, in a fixed order (`roles`, `admins`, `settings`, `audit`,
  `users`), then the host modules in the order of the `AddModule` calls.
- An exception from `Configure` stops `AddModule` at once: `InvalidOperationException` with
  the module ID and type, the original as the inner exception. A null argument to a builder
  method throws `ArgumentNullException` at once. Every other rule (names, duplicates, routes) is
  collected and reported at start (section 6), as `o.AddRole` does.
- The module builder is frozen after `Configure` returns. A captured module builder that is
  called later throws `InvalidOperationException`.
- `AddModule` after the container is built has no effect on the catalog, which is already
  frozen; it throws `InvalidOperationException` (the catalog marks itself built).

### Catalog

- `AdminModuleCatalog` (internal singleton) holds the modules and their definitions. It is
  built in the same singleton factory as `AdminPermissionRegistry`, and the registry gets its
  permissions and page assemblies from it. Both are frozen; nothing is added at run time.
- `AdminMenu` is built from the catalog (the dashboard item stays a built-in item of the shell).
- Validation errors of the catalog and of the registry go to one validator, so the host sees
  every problem in one `OptionsValidationException`.

### Lifetimes

| Thing | Lifetime | Rule |
|---|---|---|
| Module instance | Kept by the catalog for the life of the process | Called once (`Configure`). Holds no state that changes |
| Module services | What the module registers | Scoped for every service that uses `IAdminContext`, `IAdminAuthorization` or `IAdminAuditLog` (they are scoped). `IAdminUnitOfWork` is a singleton (it keeps the active unit in an async-local value), so a singleton may use it. Use `TryAdd*` for a service that two modules can share |
| Pages, tabs, widgets | Blazor components; DI with `@inject` | Scoped services resolve from the circuit scope, which lives as long as the browser tab |
| Action delegate | Stored in the definition (singleton) | It must not capture scoped services. It resolves them from `AdminActionContext.Services` (the circuit scope). A `static` lambda is recommended in the guide |
| A host or module `DbContext` | Scoped by default in the host | In a circuit, a scoped `DbContext` lives for the whole tab: its change tracker grows and a failed save leaves it unusable. The guide says: inject `IDbContextFactory<T>` and create one context per operation (per action run, per tab load), disposed at its end. AdminKit's own contexts already work this way (`AdminDbContextFactory`, internal) |
| Catalog, registry, menu | Singleton, frozen | |

### Built-in modules

The built-in features become internal `IAdminModule` classes, registered first by `AddAdminKit`.
They use the same builder, with two internal differences only:

1. Their pages are in the `AdminKit` assembly. That assembly is always scanned, so they do not
   call `AddPages`. The scanner still allows `[AdminAnyAdmin]` and `[AllowAnonymous]` only in
   this assembly (permissions R9, auth Q12), and the route prefix rule (section 6) does not
   apply to it (the sign-in pages are `/login`, `/setup`).
2. They can mark a permission `SuperAdminOnly` with an internal builder member (permissions Q1).

| Module | Permissions | Menu | Other | From |
|---|---|---|---|---|
| `roles` | `roles.manage` | item Roles in group `admin` | | #5 |
| `admins` | `admins.manage` | item Admins in group `admin` | | #4, #5 |
| `settings` | `settings.manage` | none yet | | #5 |
| `audit` | `audit.read` | item Audit in group `admin` | user tab "History"; widget "Recent admin activity" | #6 |
| `users` | `users.<type>.read`, `.edit`, `.change_email`, `.reset_password`, `.block` per user type | group `users`, item per user type | actions block, unblock, reset password; change email is a #8 dialog | #8 |

- `AdminKitPermissions.All` is replaced by the `AddPermission` calls of these modules. The
  permission names do not change (they are public API).
- The `admin` menu group (Administration) is a core group: AdminKit registers it itself, before
  the modules, and `admin` is a reserved ID (section 6, V2 and V12). `roles`, `admins` and `audit`
  join it.
- **Reserved IDs.** A host module cannot use these as its module ID or menu group ID: the
  built-in module IDs (`roles`, `admins`, `settings`, `audit`, `users`), the core group `admin`,
  the audit action prefixes without a module (`auth`, `setup`), and the first segment of every
  `AdminKit` page route that the ID rule can match (`login`, `logout`, `setup`, `invite`,
  `profile`, `dashboard`). The list is an internal constant with a unit test that compares it with
  the routes of the `AdminKit` assembly, so a new built-in page cannot be forgotten. Routes with a
  hyphen (`/access-denied`, `/not-found`) cannot clash, because a module ID has no hyphen.
- **Change email (#8)** needs an input, so it is not an action. #8 makes it a dialog on the user
  detail page. The dialog calls a #8 service, and that service calls
  `EnsurePermissionAsync("users.<type>.change_email")` in a unit (database path) and then
  `IAdminAuditLog.WriteAroundAsync` around the store call: the same steps as the runner.
- **Capabilities (#8).** A store declares its capabilities per user type when it is registered
  (`AddUserStore(key, ...)`, below). The users module registers an action only for the user types whose store
  supports it (`UserType` on the definition). So the action bar needs no per-user callback:
  availability is the permission plus the user type. Block and unblock both show; the store
  returns a failure for "already blocked", which the runner audits as `failed`. A state filter
  (for example "show unblock only for a blocked user") can come later as an optional property
  with a small user snapshot; it is not in 0.1.
- **User stores (#8).** The built-in modules are configured inside `AddAdminKit`, before the host
  can call anything on the builder, and the host's `configure` delegate runs only later, in the
  lazy options pipeline. So the `users` module cannot read the stores from the options. #8 adds
  `AdminKitBuilder.AddUserStore(key, ...)` (for example
  `AddAdminKit(...).AddUserStore<CustomerStore>("customer", ...)`; #8 sets the other parameters,
  such as the display name and the capabilities). When it is called, it records that user type in
  the `users` module at once: the permissions `users.<key>.*`, the menu item of the type in group
  `users`, and the actions that the capabilities allow. It also registers the store type in
  `Services`. The key and the capabilities come from the call, not from the store instance, so no
  DI is needed. Every rule of section 6 applies to these definitions too, and the catalog is still
  frozen when the container is built (an `AddUserStore` after that throws, as `AddModule` does).
  PR 1 of this plan changes the architecture sketch `o.AddUserStore<CustomerStore>()` to this
  form in `docs/architecture.md`; #8 implements it.
- The audit widget and tab are small (a list of the last 10 entries, a filtered list for one user
  target). They are in #7 PR 2 if #6 PR 3 merged; else #6 PR 3 adds them with the API of #7 PR 2.

### Replacing the test hook

`AdminKitTestModule` (internal, `src/AdminKit/Hosting/AdminKitTestModule.cs`) is removed in
PR 1:

- `tests/AdminKit.TestModule` gets `TestModule : IAdminModule` (ID `module`, permissions
  `module.read` granted to Admin and `module.secret` sensitive, `AddPages`, a menu group and
  items). Its routes `/module/read` and `/module/secret` already follow the prefix rule.
- `tests/AdminKit.TestHost/Program.cs`, `RoleHost`, `CodeRoleSyncTests` and
  `PermissionReadPathTests` call `AddAdminKit(...).AddModule<TestModule>()` instead of the hook.
- `RoleHost` "open" mode replaces the registry singleton with built-ins that are not
  `SuperAdminOnly`. This stays an internal test seam (it builds the registry from the catalog
  with an override list).
- `AdminKitTestEndpoints` stays until admin endpoints come (Q2).
- PR 2 and PR 3 add a test user tab, a test widget and test actions to the test module.

## 5. Extension points in detail

### Pages

- `AddPages(assembly)` adds the assembly to the catalog. The registry scans it with the merged
  `AdminPageScanner`; the router (`AdditionalAssemblies`) and `MapRazorComponents`
  (`AddAdditionalAssemblies`) already read `Registry.PageAssemblies`. So there is one list, and
  no other path adds a routable admin page.
- Routes are relative to the admin prefix. A module route is `/<module id>` or starts with
  `/<module id>/` (section 6). This rule stops a module from taking a built-in route
  (`/roles`, `/login`) or another module's route, before the duplicate check.
- A page may require a permission of another module (for example a support page that needs
  `users.customer.read`). The permission must be registered.

### Menu

- `AddMenuItem<TPage>`: `TPage` is a routable page in a page assembly of the same module (or the
  `AdminKit` assembly for a built-in module). The link is the first route template without
  parameters; a page with only parameter routes cannot be a menu item.
- The item shows only when the evaluator allows the page (the merged `AdminNavMenu` code). A group
  without visible items is hidden.
- `icon` is SVG markup or path data, as MudBlazor icon constants are (they are `string`, so no
  MudBlazor type is in the signature, ADR-0002). It comes from code, never from data.
- Order: top-level items first, then groups by their `order`, then their title key, then module
  order. Inside a group: `order`, then title key, then module order. The merged `AdminMenu` sort
  gets the module order as the last key, so the result is deterministic.

### Actions and the runner

The runner is internal (`AdminActionRunner`, scoped). The action bar component (internal, in the
`AdminKit` assembly) shows the actions of a target and calls the runner. #8 places it on the user
list (row and bulk) and on the user detail page (row).

**Dependency on #6 PR 2.** The merged plan of `WriteAroundAsync` (audit plan, section 4) writes
`succeeded` when the call returns, and takes `Before` and `After` from the entry before the call.
So a returned `AdminActionResult.Failure` and the snapshots that the action takes after its call
cannot reach the result entry. #6 PR 2 (in progress) adds a result-aware overload; #7 PR 3 uses
only that overload. The shape #7 needs (the exact names are set by #6 PR 2):

```csharp
// AdminKit.Abstractions, #6 PR 2
public sealed record AdminAuditResult(AdminAuditOutcome Outcome,   // Succeeded or Failed only
    object? Before = null, object? After = null, string? Message = null);

public interface IAdminAuditLog   // addition
{
    /// As WriteAroundAsync, but the result entry takes its outcome, before, after and message
    /// from map(result), called after the call returns. A thrown call is "failed" as before.
    Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> call,
        Func<T, AdminAuditResult> map, CancellationToken cancellationToken = default);
}
```

The runner maps `AdminActionResult` to `AdminAuditResult`: `Succeeded` → `Succeeded`,
otherwise `Failed`; `Before`, `After` and `Message` are copied. Where `Message` is stored is a
#6 PR 2 decision; #7 needs only that the outcome and the snapshots reach the result entry.

Steps of one run, for one target:

1. Find the definition by ID in the catalog. Unknown ID: refuse.
2. Check the scope again: a single run needs `Row`, a bulk run needs `Bulk`. A run outside the
   scope is refused; nothing is written.
3. Check the target type and `UserType`. A refused target gives a failure result; nothing is
   written.
4. Check the reason: when `RequiresReason`, trimmed, 1 to 1,000 characters (the audit column
   limit); else refuse. Confirmation is a UI step only; it is not a control.
5. A short unit with `EnsurePermissionAsync` only, so the check reads the database and not the
   10-second cache (permissions plan, section 4). Then the result-aware
   `IAdminAuditLog.WriteAroundAsync` (it requires that no unit is active) with `RunAsync` as the
   call: `attempted` first, then `succeeded` or `failed` from the result. A thrown exception is
   `failed` (#6), logged, and the admin sees a general error.
6. `AdminForbiddenException` from step 5: no action runs and nothing is audited (audit Q3).
   `MissingPermission` shows the access message; `MfaRequired` goes to the step-up page
   (permissions R8). The circuit stays.
7. Audit entries: action = definition `Id`, target type = `AdminUserRef.UserType`, target ID =
   `AdminUserRef.UserId`, reason; before and after from the result (redacted by #6).

What the action changes is the action's own business: it calls host code, which commits or not.
The runner never holds an AdminKit transaction around it.

Bulk: the action bar sends the selected targets. A selection of more than 100 targets (internal
constant, Q4) is refused before any run, with a message that names the limit; nothing is cut and
nothing is written. Else the runner runs the steps above once per target, each with its own
check and its own audit entries, in order. A failed or refused target does not stop the others.
The result is a summary (succeeded, failed, refused) with the first failure messages. Cancel
(closed circuit) stops after the current target.

### User tabs

- The tab host (internal `AdminUserTabs`, in the `AdminKit` assembly) takes an `AdminUserRef`.
  #8 places it on the user detail page. It shows the tabs whose `userType` is null or equal to
  the user's type, and whose permission the evaluator allows, sorted by `order`, then title key,
  then module order.
- The host renders a tab component only when the tab is selected. Each tab is in an
  `ErrorBoundary`: an exception is logged with the module ID and the tab shows a general error
  text; the page and the circuit stay.
- The user detail page itself needs `users.<type>.read` (#8). So a tab is visible only with both
  permissions.

### Dashboard widgets

- The dashboard renders the widgets whose permission the evaluator allows, sorted by `order`,
  then title key, then module order. With no visible widget it shows the merged empty text.
- Each widget has its own `ErrorBoundary`, as tabs. A widget loads its data after its first
  render (the guide says so), so a slow widget does not block the page.

### Module strings

- `UseStrings<TResources>()` sets the resource type of the module. Titles, descriptions,
  `DisplayName` and result messages are keys of `IStringLocalizer<TResources>`. A key that is not
  in the resources shows as it is (the merged shell rule).
- Built-in modules use `AdminKitStrings`. The literal-text unit test applies to the `AdminKit`
  assembly only; the guide asks module authors for the same rule.

## 6. Validation on start

Every check below adds a line to one `OptionsValidationException` (module ID and type name in
each line). The checks of the merged registry (permission names, duplicates, descriptions, page
attributes) stay as they are.

| # | Check | Error names |
|---|---|---|
| V1 | Module ID does not match `^[a-z][a-z0-9_]*$` or is longer than 50 characters | module type, ID |
| V2 | Two modules with the same ID (also the same type twice) | both types |
| V3 | `DisplayName` empty | module |
| V4 | A host module ID, or a menu group ID of a host module, is a reserved ID (section 4: built-in module IDs, `admin`, `auth`, `setup`, built-in route segments) | module type, ID |
| V5 | `AddPages` with the `AdminKit` assembly, or with the host application assembly (`IWebHostEnvironment.ApplicationName`, spike M3) | module, assembly |
| V6 | The same page assembly added twice (one or two modules) | assembly, modules |
| V7 | A page assembly with no routable component | module, assembly |
| V8 | A route of a module page that is not `/<module id>` or under `/<module id>/` | type, route |
| V9 | Two pages with the same route template after normalization (case, parameter names and constraints removed), in any assemblies, the `AdminKit` assembly included | both types, route |
| V10 | A route under a reserved path: `_blazor`, `_framework`, `_content`, the keep-alive path | type, route |
| V11 | Menu item page not routable, not in a page assembly of the module, or without a route without parameters; the same page twice in the menu | module, page type |
| V12 | Menu group ID not `<module id>` or `<module id>.<name>` (the core group `admin` is the only exception, registered by AdminKit itself); duplicate group ID; an item names an unknown group | module, group |
| V13 | Action ID: bad format, first segment not the module ID, duplicate; empty title; `RunAsync` null; `Scope` without `Row` or `Bulk` | module, action |
| V14 | Action target type other than `AdminUserRef` (0.1) | module, action, type |
| V15 | Permission of an action, tab or widget not registered | module, part, permission |
| V16 | Tab or widget component abstract, routable (`[Route]`), or registered twice for the same slot; a tab without a `[Parameter] AdminUserRef User` property | module, type |
| V17 | `userType` (tab or action) does not match `^[a-z][a-z0-9_]*$`. #8 adds the check "is a registered user type" | module, part |
| V18 | A page without `[AdminPermission]`, with `[AdminAnyAdmin]` or `[AllowAnonymous]` outside `AdminKit`, with `[Authorize]`, or with an unknown permission (merged scanner) | type, route |
| V19 | Security services replaced: the resolved `IAdminAuthorization`, `IAdminAuditLog` and `IAdminContext` are not the AdminKit types, or the `AdminKit` policy is changed (section 8) | service, found type |

V19 runs in the start service, because it resolves services. The other checks run when the
catalog is built.

## 7. Ordering and conflicts between modules

- **No overrides.** A module cannot replace, hide or extend a definition of another module: no
  page with the same route (V9), no permission with the same name, no action with the same ID,
  no group with the same ID. A clash is a start error, never "last wins". This also stops a
  module from taking a built-in page or permission.
- **Shared things are explicit.** A module may use a permission or a menu group of another module
  by name. The other module must be registered; else the start fails (V12, V15, V18).
- **Order is for display only.** Module order is the last sort key of the menu, tabs, widgets and
  actions. It never changes what is allowed.
- **Services.** Two modules that register the same service type follow the normal DI rules
  (last registration wins for a single resolve). The guide asks authors to use `TryAdd*` and their
  own types. AdminKit protects only its own security services (V19).

## 8. Security

| Extension point | Check | Where |
|---|---|---|
| Page, first request | Endpoint authorization from `[AdminPermission]` (`AdminPermissionHandler` → evaluator) | Merged |
| Page, interactive navigation | `AdminRouteView` → evaluator | Merged |
| Menu item | Page permission → evaluator (`CheckPageAsync`) | Merged; convenience only |
| User tab, widget | `IAdminAuthorization.HasPermissionAsync` → evaluator, before the component is created | Tab host, dashboard; convenience for the render, see R1 for data |
| Action, render | `HasPermissionAsync`, `UserType` and `Scope` | Action bar; convenience only |
| Action, execution | `EnsurePermissionAsync` in a unit (database path), for every target, also in bulk | Runner. **The control** |

- **No path around the scanner.** `AddPages` is the only way to add a routable admin page. The
  router and `MapRazorComponents` read the registry list, and the registry scans every assembly
  in that list. A module gets no access to the branch's endpoint builder in 0.1 (no admin
  endpoints, Q2).
- **No private hooks.** Built-in modules use the same builder. Their only internal extras (the
  `AdminKit` assembly rules and `SuperAdminOnly`) cannot be reached from a module.
- **Actions re-check.** The runner never trusts what the UI showed. It checks the permission,
  the MFA rule, the scope (row or bulk), the target type, `UserType`, the bulk limit and the
  reason again at execution. A role change between the render and the click denies the action.
- **Trust model (T14).** A module runs with full process trust: its `Configure` can register any
  service, and its components and actions run any code. AdminKit cannot stop a malicious module.
  The guide says: use only modules that you trust. V19 catches the careless cases that remove the
  check for every page: a module that registers its own `IAdminAuthorization`, `IAdminAuditLog`
  or `IAdminContext`, or changes the `AdminKit` policy.
- **Free handlers.** A Blazor event handler in a module component can call host code without a
  check (permissions R1). AdminKit cannot enforce this. The guide gives the rule: a handler calls
  a service, and the service calls `EnsurePermissionAsync`; or use an action.
- **Output.** Module titles, messages and data render through Razor encoding. No `MarkupString`
  in the shell for module text. Icons come from code.
- **Errors.** A slot exception shows a general text; the details go to the log only (no stack
  trace in the UI).

## 9. Versioning and compatibility for module authors

This section goes into the module guide.

- All AdminKit packages have one version. A module package references `AdminKit.Abstractions`
  (and `AdminKit` for the wrapper components) with a range inside one minor version before 1.0,
  for example `[0.1.0, 0.2.0)`, because a minor version may break the API before 1.0. Every break
  is in `CHANGELOG.md` with a migration note.
- `IAdminModule` never gets a new member. A new extension point is a new member of
  `IAdminModuleBuilder`; only AdminKit implements the builder, so a new member does not break a
  module (the XML docs say "not for implementation").
- Definitions (`AdminActionDefinition<T>`, `AdminActionContext<T>`, `AdminActionResult`) are
  classes. New members are optional `init` properties or new factory overloads, never new
  required members in a minor version after 1.0.
- Public contract of a module: its ID, its permission names (stored in roles), its action IDs
  (stored in the audit log) and its routes (bookmarks). The guide says to treat them as public
  API of the module package: a rename is a break. A removed permission stays in custom roles and
  grants nothing (permissions R5).
- Not a contract: menu placement and order, the shell markup, the internal components.
- A patch release never adds a start check that fails a host that started before. New
  validation rules come in a minor version, in `CHANGELOG.md`.

## 10. Tests

### Unit (`tests/AdminKit.Tests`)

- Builder: every method records the right definition; `ModuleId`; frozen after `Configure`;
  null arguments throw.
- Validation: one test per row V1 to V18, each with the expected line; several problems give one
  exception with every line.
- V19 (unit, with a service collection): a replaced `IAdminAuthorization`, `IAdminAuditLog` or
  `IAdminContext`, and a changed `AdminKit` policy, each fail with the service and the found type;
  the AdminKit registrations pass.
- Reserved IDs: the constant contains the first segment of every `AdminKit` page route that
  matches the module ID rule (reflection over the assembly), plus the built-in module IDs and
  `admin`, `auth`, `setup`.
- `AdminKitBuilder`: `AddModule` calls `Configure` exactly once; `AddModule` after the catalog is
  built throws; an exception from `Configure` names the module.
- Route normalization (V9): `/x/{id}` and `/X/{key:int}` clash; `/x/{id}` and `/x/new` do not.
- Ordering of menu, tabs, widgets and actions with equal `order` (module order decides).
- Built-in modules: the registry holds exactly the merged permission set
  (`roles.manage`, `admins.manage`, `settings.manage`, plus `audit.read` after #6) with the same
  flags. This proves the conversion changes nothing.
- Runner (fakes for the audit log, unit of work and authorization): `Success` maps to
  `succeeded` and `Failure` to `failed`, with the snapshots of the result; reason rules; a
  `UserType` or scope refusal (a row-only action in a bulk run, a bulk-only action in a single
  run) writes nothing; forbidden writes nothing; 101 targets are refused before any run with the
  limit message; bulk runs per target and keeps going after a failure; cancel stops after the
  current target.

### Components (bUnit)

- `AdminNavMenu` with module groups and items: hidden without the page permission; group hidden
  when empty; order.
- Dashboard: widgets filtered by permission; a throwing widget shows the error text and the other
  widgets render.
- `AdminUserTabs`: filter by user type and permission; lazy render of the selected tab; a throwing
  tab is contained.
- Action bar: hidden without the permission; confirmation dialog; reason field required and
  trimmed; `MfaRequired` result navigates to step-up; bulk summary.
- Module strings: a key from the module resources resolves; an unknown key shows as text.

### Integration (`tests/AdminKit.IntegrationTests`, Testcontainers PostgreSQL)

- Test host with `AddAdminKit(...).AddModule<TestModule>()`: module pages open with the permission, are denied
  without it (first request and interactive navigation), and the sensitive page is denied without
  MFA. The deny matrix of #5 now reads every page, tab, widget and action from the catalog, so a
  new module part is covered with no new test code.
- Start failures through the real host: a page assembly with a page without `[AdminPermission]`;
  `AddPages` with the host assembly (V5); a duplicate route with a built-in page (V9); a host
  module with ID `roles` or `login` (V4); a module that registers its own `IAdminAuthorization`
  (V19).
- Runner with the database: a run writes `attempted`, then `succeeded` or `failed` (from the
  result, also for a returned `Failure`) with `attempt_id` and the result snapshots; a throwing
  action writes `failed`; a permission removed after the render denies the click (database path, no cache);
  bulk writes one pair per target.
- The test hook is gone: a search test (or the build) proves that `AdminKitTestModule` is not in
  the `AdminKit` assembly.

## 11. Public API

`AdminKit.Abstractions/PublicAPI.Unshipped.txt` gets: `IAdminModule`, `IAdminModuleBuilder`
and its members, `AdminUserRef`, `AdminActionScope`, `AdminActionDefinition<TTarget>`,
`AdminActionContext<TTarget>`, `AdminActionResult`. `AdminKit/PublicAPI.Unshipped.txt` gets
`AdminKitBuilder` (`Services`, the two `AddModule` overloads) and the changed return type of
`AddAdminKit` (the line is unshipped, so it changes in place). `AdminAuditResult` and the
result-aware `WriteAroundAsync` overload are #6 PR 2 lines.

No public signature exposes a MudBlazor type (icons are `string`). `CHANGELOG.md` gets a
`[Unreleased]` entry per PR. `docs/architecture.md` "Module API" is updated to the final
signatures of section 3 and the items moved out of 0.1 (event bus, admin endpoints); ADR-0006
gets a short note that the event bus and admin endpoints wait for their first user (it already
says "extension points without a user are not shipped").

## 12. Spike (before PR 1, results in this file)

| # | Question | Fallback |
|---|---|---|
| M2 | The .NET 10 router: when does it throw on two components with the same route (at route table build, at the first render)? Does the V9 normalization match its ambiguity rules? | Make V9 stricter (any two templates with the same literal segments clash) |
| M3 | `IWebHostEnvironment.ApplicationName` is the host assembly in a normal host, in `WebApplicationFactory` and in the sample | Reject `Assembly.GetEntryAssembly()` too; V7 and V18 still catch most host page assemblies |
| M4 | An `ErrorBoundary` around a tab or widget catches an exception from `OnInitializedAsync` and from an event handler of an interactive child, and the circuit stays | A wrapper component that catches in its own lifecycle methods and renders the error text |

## 13. Risks

- **R1: data in tabs and widgets.** The tab host checks the permission before it creates the
  component, but the component loads its own data. If a module also uses the same component
  outside the slot (for example on its own page with a weaker permission), its data read has no
  check. Mitigation: the host never renders a slot without the check; the guide asks the services
  of a component to check the permission themselves.
- **R2: the change of the `AddAdminKit` return type.** Host code that chains on the
  `IServiceCollection` result (`services.AddAdminKit(...).AddX()`) stops compiling. It is
  unshipped, so no released host breaks; the sample and the tests change in PR 1.
- **R3: a module replaces an AdminKit service** that V19 does not cover (for example
  `IAdminUnitOfWork`). Full process trust (T14); V19 covers the services that remove the check
  for everything.
- **R4: route prefix rule** forces `/<module id>/...` routes. A host that wants a short route
  cannot have it. Accepted: it removes a class of clashes and shadowing; it is easy to drop later
  and hard to add later.
- **R5: user stores on the builder** (section 4). The key and the capabilities of a user type
  come from the `AddUserStore` call, so a store whose capabilities depend on run-time settings
  must resolve those settings before the call. Accepted: capabilities describe what a store type
  can do, not a run-time state. #8's plan uses this shape.
- **R6: bulk on a large selection** holds the circuit for up to 100 host calls. Mitigation: the
  limit (a larger selection is refused), per-target checks, cancel on circuit close, progress in
  the action bar.
- **R9: #6 PR 2 ships without the result-aware overload.** Then #7 PR 3 cannot audit a
  `Failure` correctly. Mitigation: #7 PR 3 waits for it; the overload is named as a dependency
  here and in #6 PR 2.
- **R7: the generic `AddAction<TTarget>`** with one supported type can look like more than it is.
  Mitigation: V14 with a clear message; #14 adds entity targets to the same method.
- **R8: merge order with #6 PR 3** (audit page, widget, tab). Covered by the "second PR converts"
  rule in section 1.

## 14. Decisions (maintainer answers in the plan review)

The review agreed with the recommendations of Q1 to Q8 and added the details in this table. Q9
comes from review finding 4.

| # | Question | Decision |
|---|---|---|
| Q1 | Public event bus (`IAdminEvent`, `IAdminEventBus`, `AddEventHandler`, the event records of #4, #5 and #8) in 0.1 | No. No 0.1 module consumes an event; a host reacts to a user block in its own `IAdminUserStore.SetBlockedAsync`. `AddEventHandler` comes later as a new builder member (no break). Follow-up issue #38; the #7 checklist links it. The internal after-commit callback stays |
| Q2 | `MapAdminEndpoints` in 0.1 | No. No 0.1 user; first user is an export (#14 or a later audit export). The test hook `AdminKitTestEndpoints` stays |
| Q3 | `grantTo` of `AddPermission`: default `Admin` (sketch) or no default | No default. The module author decides |
| Q4 | Bulk limit per run | 100 targets, internal constant. A larger selection is refused with a message that names the limit; it is never cut |
| Q5 | Public action runner (an action button for module pages) in 0.1 | No. With #14. Module pages call their own services, which check |
| Q6 | Where the sample custom module of issue #7 goes | #10, in a separate project. #7 closes with the test module; the checkbox moves to #10 |
| Q7 | Route prefix rule (`/<module id>/...`) | Yes (V8), plus the reserved IDs (section 4, V4) |
| Q8 | Generic `AddAction<TTarget>` or `AddUserAction` now | Generic. #14 adds entity targets to the same method |
| Q9 | An action mode inside `IAdminUnitOfWork` (`AdminTransaction`) | Not in 0.1: no user, and a module `DbContext` has no public way to join the unit. Every action is a host call audited with the result-aware `WriteAroundAsync` |

No open questions at the moment.

## 15. PR split

1. **Spike** M2 to M4 (no PR to `main`); results in this file.
2. **PR 1: modules, permissions, pages, menu.** `IAdminModule`, `IAdminModuleBuilder` (strings,
   permissions, pages, menu groups and items), `AdminKitBuilder` and its `AddModule` overloads,
   `AdminModuleCatalog`, validation V1 to V13 and V18 to V19, built-in modules `roles`, `admins`,
   `settings` (and `audit` if #6 PR 3 merged), `AdminMenu` from the catalog, test hook removed,
   test module as a real module, deny matrix reads the catalog. `docs/architecture.md` and the
   first part of the module guide.
3. **PR 2: UI slots.** `AdminUserRef`, `AddUserTab`, `AddDashboardWidget`, the tab host for #8,
   the dashboard widgets, error boundaries, V15 to V17 for slots, the audit tab and widget if #6
   PR 3 merged. Test tab and widget in the test module.
4. **PR 3: actions.** `AdminActionDefinition<T>`, `AdminActionContext<T>`, `AdminActionResult`,
   `AdminActionScope`, the runner, the action bar and dialogs, bulk, V13 to V15 for actions, test
   actions on a test page. Needs #6 PR 2 with the result-aware `WriteAroundAsync` overload. Rest of the
   module guide. Closes #7 (with Q6).

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry,
`PublicAPI.Unshipped.txt` lines, `docs/architecture.md` updated where this plan adds a detail
(`AdminKitBuilder`, the reserved IDs, the route prefix rule, the validation list, the runner
steps, the items moved out of 0.1).

## Revision log

- Round 1: first version for plan review.
- Round 2 (plan review CHANGES, 1 🔴, 3 🟠, 2 🟡): actions use the result-aware
  `WriteAroundAsync` overload of #6 PR 2, stated as a dependency, so a `Failure` and the after
  snapshot reach the audit (section 5); `AddAdminKit` returns `AdminKitBuilder` with `AddModule`,
  each module is configured once, packages extend the builder (old V4, R2 and spike M1 removed);
  change email is a #8 dialog, actions have the reason as their only input, availability is the
  permission plus the user type (no `IsAvailable`); the `AdminTransaction` mode is removed (Q9);
  reserved IDs (new V4) with the core group `admin` (V12), the runner checks the scope again, a
  selection over 100 is refused, V19 unit tests; lifetimes: `IAdminUnitOfWork` is a singleton,
  module `DbContext` per operation with `IDbContextFactory`. Q1 to Q9 recorded as decisions; event
  bus follow-up #38.
- Round 3 (plan review APPROVED with one 🟠): user stores are registered with
  `AdminKitBuilder.AddUserStore(key, ...)`, which records the permissions, menu item and actions
  of that user type in the `users` module when it is called (section 4, R5); the package example
  uses the builder form (`builder.AddStoreBilling(...)`).
- PR 3 (implementation note): `AdminActionResult` has no `Before`. The merged result-aware
  `WriteAroundAsync` (#6 PR 2) takes `before` from the entry, which is written before the call, and
  `after`, outcome and reason from the result; so the result carries `After` and `Message` only. A
  `Before` property can come later as an optional member, if the audit overload gets one. The
  action bar asks for the confirmation and the reason inline under the buttons, not in a modal
  dialog.
