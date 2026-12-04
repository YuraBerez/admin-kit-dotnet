# Implementation plan: permission-based roles (#5)

- Issue: #5 (Permission-based roles: built-in and custom roles)
- Status: round 2, after plan review. Review fixes and maintainer decisions are in; no second
  review round.
- Fixed decisions: ADR-0001 to ADR-0010, `docs/architecture.md` and the core plan
  ([core-shell.md](core-shell.md)). This plan builds on the public API that the core plan gives
  (`AdminKitDbContext` in schema `admin`, `IAdminUnitOfWork`, `IAdminContext`, `AdminActor`, the
  `AdminKit` cookie scheme and policy, the internal menu registry, `AdminAuthenticationState`).
  Where this plan adds a detail that the documents do not give, it says so.

## 1. Scope

| In #5 | Not in #5 (owner) |
|---|---|
| Permission registry: definitions, name rules, validation on start | `IAdminModuleBuilder.AddPermission` and the other module extension points (#7). #5 gives the registry that #7 writes to |
| Built-in roles SuperAdmin, Admin, Manager: rows with fixed IDs, permission sets from code | Admin accounts, sign-in, invitations, deactivation, the security stamp check (#4) |
| Custom roles: tables, migration, role service, pages (list, create, edit, delete) | The admin list and detail pages, where the role picker is placed (#4) |
| Code roles: `o.AddRole(...)` and the sync on start | The audit table and `IAdminAuditLog` (#6). #5 defines the audit entries and a hook |
| Role assignment: service, rules and a role picker component (the seam for #4) | The public event bus and `IAdminEvent` (#7). #5 defines the event shape |
| `IAdminAuthorization`, `[AdminPermission]`, `[AdminAnyAdmin]`, `AdminForbiddenException` | The action runner, row and bulk actions (#7) |
| One evaluator for endpoints, the router, components and services | Page assemblies of modules and their scan (#7). #5 scans the `AdminKit` assembly and gives the scanner to #7 |
| `AuthorizeRouteView`, the access-denied page, menu filtering by permission | Users module permissions `users.<type>.*` (#8) |
| The MFA rule for sensitive permissions (reads `IAdminContext.IsMfaSession`) | The `amr` claim, TOTP step-up page, `o.Mfa` policy (#4) |
| `AdminAuthorizeView` wrapper component | Other wrappers: table, form, dialog, action button (#7, #8) |
| The deny-matrix test helper, used again by #6, #7, #8 | |

Order with #3 and #4: #5 starts after #3 PR 3 (shell) merges. #4 and #5 can run in parallel.
Until #4 merges, tests use the test cookie helper of #3 with the claims that #4 will issue
(`ClaimTypes.NameIdentifier` = admin ID, `amr`). Table `admin_roles` references `admins`; the
PR that merges second adds the foreign key (unreleased migrations are squashed before 0.1.0,
core plan Q2). See Q7.

## 2. Permission registry

### Definition

```csharp
// internal; #7's AddPermission and the built-in modules write it
internal sealed record AdminPermissionDefinition(
    string Name,              // "roles.manage"
    string ModuleId,          // "roles"; must equal the first segment
    string Description,       // resource key or text; shown in the role editor
    AdminBuiltInRoles GrantTo,// built-in roles that get it; SuperAdmin always does
    bool Sensitive,           // needs an MFA session
    bool SuperAdminOnly);     // cannot be put in a custom or code role (built-in modules only)
```

`SuperAdminOnly` is a detail that the architecture does not give. It implements "only SuperAdmin
manages admins and roles" (architecture, security principles) for `admins.manage`,
`roles.manage` and `settings.manage`. It is internal: third-party modules do not get it in 0.1
(see Q1).

### Name rules

`<module>[.<scope>].<action>` (ADR-0005). Regex:
`^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*){1,2}$`, at most 100 characters.

- Two or three segments. The first segment equals the module ID; the last is the action.
- No wildcards in 0.1. A role holds explicit names; SuperAdmin is "every registered permission".
- Names compare ordinal (they are lowercase by the regex).

### Declaration

- Built-in modules register through an internal `AdminPermissionRegistryBuilder` during
  `AddAdminKit`. #7 makes `IAdminModuleBuilder.AddPermission(name, description, grantTo,
  sensitive)` write to the same builder, with the module ID of the module.
- The registry is frozen when the host is built (singleton `AdminPermissionRegistry`, immutable
  dictionary). No permission is added at run time.

Built-in permissions in #5:

| Permission | Module | Grant to | Sensitive | SuperAdmin only |
|---|---|---|---|---|
| `roles.manage` | roles | none | yes | yes |
| `admins.manage` | admins | none | yes | yes |
| `settings.manage` | settings | none | yes | yes |

`admins.manage` is declared here because the role assignment check needs it; #4 adds the pages
that use it. `audit.read` comes with #6, `users.<type>.*` with #8.

### Validation on start

The registry builder validates when the host is built (with the other options validation of the
core plan, section 7). Every failure is an `OptionsValidationException` that lists all problems:

| Check | Error |
|---|---|
| Name does not match the regex | name and rule |
| First segment is not the module ID | name and module ID |
| Same name registered twice (also from two modules) | name and both module IDs |
| Empty description | name |
| `SuperAdminOnly` with `GrantTo` other than `None` | name |
| A code role (`o.AddRole`) names an unknown or `SuperAdminOnly` permission | role and permission |
| A code role name is reserved, empty, longer than 64 characters or given twice | role name |
| A routable component in a page assembly has no `[AdminPermission]` and no `[AdminAnyAdmin]`, or has both, or names an unknown permission | full type name and route of every such component |

The page scan in #5 covers the `AdminKit` assembly. #7 adds the module page assemblies to the
same internal `AdminPageScanner`.

## 3. Roles

### Kinds

| Kind | Source | Permissions | UI |
|---|---|---|---|
| `built_in` | Migration seed with fixed IDs | From code at start: SuperAdmin = every registered permission; Admin and Manager = the permissions with that flag in `GrantTo` | Read-only |
| `code` | `o.AddRole(...)`, synced on start | From code, stored in `role_permissions` | Read-only; can be assigned |
| `custom` | Created in the UI | Stored in `role_permissions` | Create, edit, delete |

The three built-in roles: `SuperAdmin`, `Admin`, `Manager`. Their names are reserved for every
other role (case-insensitive). Their IDs are internal constants, because #4 needs the SuperAdmin
ID for `create-superadmin` and the setup token.

### Tables (migration `Roles`)

| Table | Columns | Notes |
|---|---|---|
| `roles` | `id uuid PK`, `name text`, `normalized_name text UNIQUE`, `description text NULL`, `kind text CHECK (kind IN ('built_in','code','custom'))`, `created_at timestamptz`, `updated_at timestamptz`, `updated_by text`, `version int` (concurrency token), `code_removed_at timestamptz NULL` | Three seed rows (`built_in`). `normalized_name` = upper invariant; `updated_by` is `text` for system actors (as `settings`) |
| `role_permissions` | `role_id uuid FK roles ON DELETE CASCADE`, `permission text`, PK (`role_id`, `permission`) | No rows for built-in roles |
| `admin_roles` | `admin_id uuid`, `role_id uuid FK roles ON DELETE RESTRICT`, `assigned_at timestamptz`, `assigned_by text`, PK (`admin_id`, `role_id`), index on `role_id` | FK to `admins` ON DELETE CASCADE: see section 1 and Q7 |

Additions to the data model in `docs/architecture.md`: `normalized_name`, `created_at`,
`updated_by`, `code_removed_at`, `assigned_at`, `assigned_by`.

### Code roles: sync

```csharp
builder.Services.AddAdminKit(o =>
{
    o.UseNpgsql(cs);
    o.AddRole("Support", "users.customer.read", "users.customer.reset_password");
});
```

The sync makes the `code` rows equal to the code. It runs:

- after `admin-kit migrate` (CLI) and after `ApplyMigrationsOnStart`;
- else once, on the first authorization check or role query of the process (lazy, because the
  core plan does not touch the database on start). A failed sync is logged and runs again on
  the next check. Until it succeeds, code roles give no permissions (fail closed); built-in
  roles work, because they do not need the sync.

It runs in one unit of work under `pg_advisory_xact_lock(<constant key>)`, so two instances do
not sync at the same time. Actor: `system:role-sync`.

| Case | Result |
|---|---|
| No row with the name | Insert (`kind = code`) and its permissions |
| `code` row, other permissions | Replace the permissions with the code set; `version + 1`; audit entry |
| `code` row, same permissions | Nothing |
| `code` row with `code_removed_at` and the role is in code again | Clear `code_removed_at`; set the permissions |
| `custom` row with the same name | Conflict: the code role is **not** applied. Error in the log on every sync; a warning on the roles page. The custom role does not change (Q3) |
| `code` row whose role is no longer in code | Fail closed: delete its permissions, set `code_removed_at`. Assignments stay. The roles page shows "Removed from code" with two actions for SuperAdmin: delete, or convert to custom (Q2) |
| A stored permission is no longer registered (module removed) | Not granted (evaluation uses the registry). Warning in the log. Shown as "unknown" in the editor; removed on the next save |

UI edits never touch a code role, so there is no merge between code and UI. To change a code
role, change the code. To own a role in the UI, do not declare it in code.

## 4. Authorization check

### One evaluator

The internal `AdminPermissionEvaluator` is the only place that decides. Endpoints, the router,
`AdminAuthorizeView`, the menu and `IAdminAuthorization` all call it. For a principal and a
permission name it runs these steps; the first that fails gives the result:

1. The principal comes from the `AdminKit` scheme (`identity.AuthenticationType == "AdminKit"`)
   and has an admin ID. Else `NotSignedIn`.
2. The permission is registered. Else deny (`MissingPermission`) and an error in the log.
3. The admin's effective set (section "Effective set and cache") contains it. Else
   `MissingPermission`.
4. The permission is not sensitive, or the session `amr` contains `mfa`. Else `MfaRequired`.

- `AdminPermissionAttribute : AuthorizeAttribute, IAuthorizationRequirementData` sets
  `Policy = "AdminKit"` and `AuthenticationSchemes = "AdminKit"`, and returns one
  `AdminPermissionRequirement`. With a named policy, the host's `DefaultPolicy` (for example a
  JWT-only policy) is not combined into the page's policy; spike P1 checks this. The internal
  `AdminPermissionHandler : AuthorizationHandler<AdminPermissionRequirement>` calls the
  evaluator with `context.User`. So endpoint authorization (first SSR request, admin endpoints)
  and `AuthorizeRouteView` use the same code, and no global `IAuthorizationPolicyProvider` is
  replaced. Spike P1 checks that `AuthorizeRouteView` and `AuthorizeView` in .NET 10 read
  `IAuthorizationRequirementData`. Fallback: a policy provider that handles only names with the
  prefix `AdminKit.Permission:` and passes every other name to the provider that was registered
  before it; a start check fails when the host replaces it after `AddAdminKit`.
- `[AdminAnyAdmin]` is `AuthorizeAttribute` with `Policy = "AdminKit"`. It is allowed on the
  dashboard, the access-denied page, the not-found page and the admin's own profile (#4).
- `IAdminAuthorization` (scoped) calls the evaluator with the principal of
  `AdminAuthenticationState` (the same source as `IAdminContext`). It never reads
  `IHttpContextAccessor`.
- Step 1 stops a host principal (for example JWT) with the same `NameIdentifier` value.
- An admin that #4 marks inactive has an empty set (the set query joins `admins.is_active` after
  #4 merges).

### Where the check runs

| Place | Check | Note |
|---|---|---|
| First request of a page (SSR, prerender) | Endpoint authorization from the page attribute | 403 → `AccessDeniedPath = "/access-denied"`; MFA reason → step-up page of #4 |
| Interactive navigation | `AuthorizeRouteView` in `AdminRoutes` | Not signed in → full reload to login; denied → access-denied content |
| Menu | `AdminNavMenu` asks the evaluator for the page type of each item | Convenience only |
| Buttons and UI parts | `AdminAuthorizeView Permission="..."` | Convenience only |
| Every write | The service method calls `EnsurePermissionAsync` first, inside its unit of work | **The control.** Components never hold the check alone |
| Admin endpoints | Endpoint authorization from `[AdminPermission]` metadata (#7 maps them) | |

Rule for AdminKit code (and in the module guide, #7, #10): a Blazor event handler calls a service
method; the service method checks. A check at render time is never the reason an action is
allowed. #7's action runner does the same for actions.

### Effective set and cache

- Query: the admin's roles (`admin_roles` join `roles`), the stored permissions of `code` and
  `custom` roles, plus the code sets of the built-in roles. Result: an immutable set, filtered by
  the registry.
- **Two read paths.** The evaluator selects the path from the unit of work, not from the caller:

  | Caller | Path |
  |---|---|
  | `IAdminAuthorization` inside an active unit of work (every write, every role service method, the caller set in E4–E7, the target set in E7) | Database, in that transaction, no cache. Read once per unit (memo on the unit) |
  | Endpoint and router authorization, menu, `AdminAuthorizeView`, `HasPermissionAsync` outside a unit | Cache |

  So a revoke on one instance denies the next write on every instance at once. Only what the
  admin can see (pages, menu, buttons) can be up to 10 seconds old on another instance.
- Cache: internal singleton, key admin ID, value the set and the generation it was read in,
  absolute lifetime 10 seconds (`TimeProvider`).
- **Generation counter.** The cache has a `long` generation. A read takes the generation before it
  queries; it stores its result only when the generation is still the same. A role change
  increments the generation and clears the cache. So a read that started before the commit cannot
  put the old set back.
- **After-commit callback.** The core unit of work joins an outer unit without a sign. So a role
  change does not clear the cache itself; it registers an internal callback on the active unit
  (`AdminUnitOfWork.Current.OnCommitted(Action)`, a detail that the core plan does not give).
  The outermost unit runs the callbacks after its real commit, in order, and drops them on a
  rollback. A failed callback is logged; the commit stays. The cache clear, the generation
  increment, `AdminPermissionsChanged` and the events for #7 all use it. #6 and #7 use the same
  callback for their after-commit work.
- Other instances see the change when their entry expires (at most 10 seconds; decision Q5).

### A role change during a live circuit

"Takes effect without a restart":

| Change | This instance | Other instances |
|---|---|---|
| Permissions of a role, or an assignment | Cache cleared by the after-commit callback. The next action of every open circuit reads the database and is denied. An internal `AdminPermissionsChanged` notification (singleton, after the commit) makes every open admin layout check the current page again; a denied page goes to access-denied. Menu and `AdminAuthorizeView` render again | The next action (a write) is denied at once, because writes read the database. Navigation, menu and buttons follow after at most 10 seconds. The open page stays visible until then |
| Assignment of the admin changed | As above. Also the admin's security stamp changes (ADR-0004, #4 seam `IAdminSecurityStamp.RenewAsync(adminId)`, a no-op until #4), so the circuit ends at its next revalidation and the cookie is not accepted again | Same, after the stamp revalidation |
| Role permission edit (many admins) | No stamp change: the sets are read live, and a stamp change would sign out every admin of the role | |

Data already rendered on a page stays on the screen until the page checks again. This is
accepted: the control is on writes and on new reads.

### Sensitive permissions and MFA

- A sensitive permission is denied with `MfaRequired` when `IAdminContext.IsMfaSession` is false
  (endpoint: principal `amr`). This holds at action time, also after a role change in the same
  session (ADR-0004).
- `AdminForbiddenException.Reason == MfaRequired`: the shell sends the admin to the #4 step-up
  page with a return URL (full reload, because the step-up is a static SSR form). Until #4, the
  access-denied page shows "This action needs a session with two-factor sign-in".
- A role that holds a sensitive permission does not change `IsMfaSession`; only a new sign-in or
  a step-up does.

## 5. Role management

### Services (internal)

```csharp
internal interface IAdminRoleService
{
    Task<IReadOnlyList<AdminRoleSummary>> ListAsync(CancellationToken ct);
    Task<AdminRoleDetails?> GetAsync(Guid roleId, CancellationToken ct);
    Task<Guid> CreateAsync(string name, string? description, IReadOnlySet<string> permissions, CancellationToken ct);
    Task UpdateAsync(Guid roleId, int version, string name, string? description,
        IReadOnlySet<string> permissions, CancellationToken ct);
    Task DeleteAsync(Guid roleId, int version, CancellationToken ct);
    Task ConvertToCustomAsync(Guid roleId, int version, CancellationToken ct); // code_removed_at only
}

internal interface IAdminRoleAssignmentService   // the seam for #4
{
    Task<IReadOnlyList<Guid>> GetRolesAsync(Guid adminId, CancellationToken ct);
    Task SetRolesAsync(Guid adminId, IReadOnlySet<Guid> roleIds, CancellationToken ct);
    // Invitations (#4). At create: the caller from IAdminContext. At accept: the inviter
    // (admin_invitations.created_by), because the accept request is anonymous.
    Task EnsureCanAssignAsync(IReadOnlySet<Guid> roleIds, CancellationToken ct);
    Task EnsureInviterCanAssignAsync(Guid inviterId, IReadOnlySet<Guid> roleIds, CancellationToken ct);
    // Deactivate/delete (#4). Throws InvalidOperationException when no unit of work is active:
    // the check and the write must be in one transaction.
    Task EnsureNotLastSuperAdminAsync(Guid adminId, CancellationToken ct);
}
```

**Invitations (decision for #4).** The invite is checked twice: at create with
`EnsureCanAssignAsync` (E1, E6, E8 for the caller) and again at accept with
`EnsureInviterCanAssignAsync`, in the accept transaction, against the inviter's current set from
the database. The inviter must be active, hold `admins.manage`, and pass E6 and E8 for every
role of the invite. MFA is not checked at accept (the inviter is not in the session). If the
check fails, the accept fails with the uniform "This invitation is no longer valid" message and a
log warning; the invitation stays unused. Chosen over "cancel pending invites when an admin
loses `admins.manage`", because one check at accept also covers a deactivated inviter, a changed
role set and an invite made before an upgrade, and needs no extra hook on every role change.

Every method runs in `IAdminUnitOfWork.ExecuteAsync`. Read methods need `roles.manage` (list,
get) or `admins.manage` (`GetRolesAsync`). Write methods apply the rules below in this order and
throw `AdminForbiddenException` or `AdminRoleException` (internal; validation and conflict
errors that the page shows). A stale `version` gives a concurrency error ("The role was changed
by another admin. Reload.").

### Rules

| # | Rule | Applies to |
|---|---|---|
| E1 | Caller has `roles.manage` (role writes) or `admins.manage` (assignment); both sensitive, so an MFA session too | All writes |
| E2 | `built_in` and `code` roles cannot be edited or deleted, by any caller, also SuperAdmin | Update, delete |
| E3 | Every permission of the new set is registered and not `SuperAdminOnly` | Create, update |
| E4 | The new set is a subset of the caller's effective set | Create, update |
| E5 | The current set of the role is a subset of the caller's set (no edit or delete of a stronger role) | Update, delete |
| E6 | Every role added or removed has a set that is a subset of the caller's set | Assignment |
| E7 | The target admin's effective set is a subset of the caller's set (no change to a stronger admin) | Assignment |
| E8 | Only a SuperAdmin adds or removes the SuperAdmin role | Assignment |
| E9 | At least one active admin keeps the SuperAdmin role | Assignment, #4 deactivate/delete |
| E10 | A role with assigned admins cannot be deleted (the error shows the count) | Delete (Q6) |
| E11 | Name: trimmed, 1 to 64 characters, unique case-insensitive, not reserved. Reserved = the built-in names and the names of the code roles declared in this process (`o.AddRole`), also before their first sync | Create, update |

Every caller set in E1 and E4–E8 and the target set in E7 come from the database in the unit's
transaction (section 4, "Two read paths"), never from the cache.

With the 0.1 permission table, only a SuperAdmin has `roles.manage` and `admins.manage`, so E4
to E7 always pass for a real caller. They are still in the service and tested with a test-only
registry that drops `SuperAdminOnly`, so the rule holds when Q1 opens these permissions to
custom roles. Self-assignment needs no extra rule: E6 allows only roles that give nothing new.

**E9 and concurrency.** Two SuperAdmins that remove each other at the same time would each see
two SuperAdmins. So every change that can remove a SuperAdmin first takes
`SELECT ... FROM admin.roles WHERE id = <SuperAdmin ID> FOR UPDATE` in its transaction, then
counts the active SuperAdmins. The second transaction waits and then sees one. A lock without the
write in the same transaction protects nothing, so `EnsureNotLastSuperAdminAsync` throws
`InvalidOperationException` when `AdminUnitOfWork.Current` is null.

### Pages (roles module, `AdminKit` assembly)

| Route | Attribute | Content |
|---|---|---|
| `/roles` | `[AdminPermission("roles.manage")]` | Table: name, kind, number of permissions, number of admins; "New role"; warnings for sync conflicts and roles removed from code |
| `/roles/new` | `[AdminPermission("roles.manage")]` | Name, description, permission picker |
| `/roles/{id:guid}` | `[AdminPermission("roles.manage")]` | Custom: edit form, delete with confirmation. Built-in and code: read-only view with the source ("Built in", "Defined in code"); for a removed code role: delete or convert |
| `/access-denied` | `[AdminAnyAdmin]` | 403 content, the MFA message |

- Permission picker: grouped by module, with description and a "sensitive" mark. A permission
  that the caller does not hold, or that is `SuperAdminOnly`, is disabled (convenience; E3 and
  E4 are the control).
- Menu item "Roles" in group "Administration".
- `Dashboard` and `NotFound` get `[AdminAnyAdmin]`.
- Role picker component (internal, for #4): multi-select of roles; roles that fail E6 or E8 are
  disabled. #4 places it on the admin detail and invite pages and calls
  `IAdminRoleAssignmentService`.
- All text in `AdminKitStrings.resx`.

## 6. Audit and events

#6 owns the audit table and `IAdminAuditLog`; #7 owns the event bus. #5 defines what they get and
calls an internal hook in the same unit of work, so #6 only replaces the hook:

```csharp
internal interface IAdminRoleAuditHook   // default: no-op; #6 writes audit entries
{
    Task OnRoleChangedAsync(AdminRoleChange change, CancellationToken ct);
}

internal sealed record AdminRoleChange(
    string Action,                 // see the table
    Guid RoleId, string RoleName,
    AdminRoleSnapshot? Before, AdminRoleSnapshot? After,
    Guid? AdminId = null);         // assignment only

internal sealed record AdminRoleSnapshot(string Name, string? Description, string Kind,
    IReadOnlyList<string> Permissions);   // sorted
```

| Action | When | Actor |
|---|---|---|
| `roles.create` | Custom role created | admin |
| `roles.update` | Custom role changed | admin |
| `roles.delete` | Custom role deleted | admin |
| `roles.convert` | Removed code role converted to custom | admin |
| `roles.sync` | Code role inserted, changed or marked removed | `system:role-sync` |
| `admins.roles.assign` | Roles of an admin changed (before/after = role names) | admin |

- The hook runs inside the transaction, so the change and its audit entry commit together
  (architecture, "Audit and transactions").
- Denied attempts are logged (warning, with actor, permission and reason), not audited. #6 can
  decide to audit them.
- Event for #7, published after the commit: `AdminRoleChanged(Guid RoleId, string RoleName,
  string Action)` and `AdminRolesAssigned(Guid AdminId, IReadOnlyList<Guid> Added,
  IReadOnlyList<Guid> Removed)`. In #5 the internal `AdminPermissionsChanged` notification
  (section 4) is the only consumer; #7 makes the records public `IAdminEvent` types.

## 7. Public API

Every member gets XML docs and a `PublicAPI.Unshipped.txt` line.

### AdminKit.Abstractions

```csharp
namespace AdminKit;

/// Checks a permission for the actor of IAdminContext. A sensitive permission also needs
/// an MFA session. Reads current data; a role change takes effect without a new sign-in.
/// Inside an active IAdminUnitOfWork it reads the database in that transaction (no cache).
public interface IAdminAuthorization
{
    Task<bool> HasPermissionAsync(string permission, CancellationToken ct = default);
    /// Throws AdminForbiddenException when HasPermissionAsync would return false.
    Task EnsurePermissionAsync(string permission, CancellationToken ct = default);
}

public sealed class AdminForbiddenException : Exception
{
    public AdminForbiddenException(string permission, AdminForbiddenReason reason);
    public string Permission { get; }
    public AdminForbiddenReason Reason { get; }
}

public enum AdminForbiddenReason { NotSignedIn = 0, MissingPermission = 1, MfaRequired = 2 }

/// The permission that a routable admin page needs. Exactly one per page.
/// Sets Policy = "AdminKit" and AuthenticationSchemes = "AdminKit".
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AdminPermissionAttribute : AuthorizeAttribute, IAuthorizationRequirementData
{
    public AdminPermissionAttribute(string permission); // : base("AdminKit")
    public string Permission { get; }
    public IEnumerable<IAuthorizationRequirement> GetRequirements();
}

/// The page is open to every signed-in admin. Allowed only for shell pages and the own profile.
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AdminAnyAdminAttribute : AuthorizeAttribute
{
    public AdminAnyAdminAttribute();
}

/// Built-in roles that a module permission is granted to. SuperAdmin has every permission.
[Flags]
public enum AdminBuiltInRoles { None = 0, Admin = 1, Manager = 2 }
```

`AdminBuiltInRoles` is used by #7's `AddPermission`; it is in #5 because the registry needs it.
`AdminPermissionRequirement` stays internal; `GetRequirements` returns it as
`IAuthorizationRequirement`.

### AdminKit

```csharp
namespace AdminKit;

public sealed class AdminKitOptions
{
    // existing members from #3 ...

    /// Declares a role from code. It is created or updated on sync, is read-only in the UI,
    /// and can be assigned to admins. Every permission must be registered.
    public AdminKitOptions AddRole(string name, params string[] permissions);
}
```

```csharp
namespace AdminKit.Components;

/// Renders ChildContent when the current admin has Permission (a sensitive one also needs MFA).
/// Renders again when permissions change. Convenience only: the action must check again.
public partial class AdminAuthorizeView : ComponentBase   // AdminAuthorizeView.razor
{
    [Parameter, EditorRequired] public string Permission { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }
    [Parameter] public RenderFragment? NotAuthorized { get; set; }
}
```

Public types from `.razor` pages (roles pages, access-denied) follow core decision Q3: namespace
`AdminKit.Shell`, `[EditorBrowsable(Never)]`, not a contract. The permission names
`roles.manage`, `admins.manage` and `settings.manage` are public API (ADR-0005) and go in
`CHANGELOG.md`.

Not public: the registry, the evaluator, the handler, the cache, the role services, the sync,
the role picker, the audit hook, the scanner.

## 8. Tests

Tests first for each part.

### Unit (`tests/AdminKit.Tests`)

- Name regex: valid (`audit.read`, `users.customer.reset_password`) and not valid (one segment,
  four segments, uppercase, leading digit, dash, empty, 101 characters, wrong module segment).
- Registry validation: every row of the section 2 table, and a list with several errors.
- Built-in sets: SuperAdmin = all; Admin and Manager by flag; `SuperAdminOnly` only in SuperAdmin.
- Evaluator: union of several roles; unknown stored permission not granted; non-AdminKit
  principal denied; unregistered permission denied; sensitive without `mfa` → `MfaRequired`;
  with `mfa` → allowed; no roles → denied.
- Cache: entry expires after 10 seconds (`FakeTimeProvider`); cleared by the after-commit
  callback; a read that took generation N does not store its result after the generation moved
  to N+1 (the stale read is forced between the query and the store with a test hook).
- Read path: inside an active unit the evaluator queries and does not touch the cache; outside it
  uses the cache.
- After-commit callback: runs once after the outermost commit; does not run after a rollback; in
  a nested unit it waits for the outer commit, also when the inner unit returns first.
- Rules E1 to E11 as a decision table over a pure internal `RoleRules` class.
- Code role validation: reserved names in any case, duplicates, unknown and `SuperAdminOnly`
  permissions.

### Components (bUnit)

- `AdminAuthorizeView`: renders with the permission, renders `NotAuthorized` without; renders
  again after `AdminPermissionsChanged`.
- `AdminNavMenu`: an item whose page needs a permission that the admin lacks is not rendered.
- Role editor: built-in and code roles render read-only (no save, no delete); the picker
  disables `SuperAdminOnly` permissions and permissions the caller lacks.
- Layout: a page check that fails after `AdminPermissionsChanged` navigates to access-denied.

### Integration (`tests/AdminKit.IntegrationTests`)

- **Migration.** Tables, constraints and the three seed rows; `HasPendingModelChanges()` false.
- **Deny matrix (internal helper `AdminDenyMatrix`, reused by #6, #7, #8).** It reads every
  routable component from the page scanner and every admin endpoint from the branch's endpoint
  data source. For each page: GET with an admin without the permission → 403 (or 302 to
  access-denied); with the permission → 200; a sensitive permission without `mfa` → denied; with
  a host JWT only → 302 to login. For each `[AdminAnyAdmin]` page: any admin → 200, anonymous →
  302. The helper fails when a page or endpoint has no case (so a new page cannot skip it).
- **Every role service method** without the permission, and with it but without MFA: throws
  `AdminForbiddenException` and leaves the database unchanged.
- **Privilege escalation.**
  - A non-SuperAdmin with every permission except the `SuperAdminOnly` ones cannot list, create,
    edit or delete roles, and cannot assign roles (itself or others).
  - With the test registry that drops `SuperAdminOnly` (E4–E7 reachable): an admin with
    `roles.manage` cannot create or edit a role with a permission it lacks; cannot edit or
    delete a role stronger than itself; cannot add a stronger role to itself or another admin;
    cannot change the roles of a stronger admin; cannot add or remove SuperAdmin.
  - No caller, SuperAdmin included, can edit or delete a built-in or code role (service call
    with a forged role ID).
  - A permission name that is not registered, or `SuperAdminOnly`, in a create call is rejected.
- **Last SuperAdmin.** Removing SuperAdmin from the only SuperAdmin fails; with two, it works
  once. Two parallel transactions that each remove the other: exactly one succeeds.
- **Code roles.** Insert; change in code → permissions replaced; same set → no write (version
  unchanged); removed from code → no permissions, assignments kept, `code_removed_at` set;
  back in code → restored; name clash with a custom role → custom role unchanged, error logged;
  two hosts sync at the same time on one database → one result, no error; the sync runs after
  `admin-kit migrate`.
- **Live change.** One DI scope stands for a circuit (as the core plan's tests do): it passes a
  check; another scope removes the permission; the first scope's next `EnsurePermissionAsync`
  throws. Two hosts on one database: the change in host A is denied in host B after the cache
  lifetime (`FakeTimeProvider`), and not before.
- **Assignment.** `SetRolesAsync` changes the roles, calls the stamp seam once, and clears the
  cache only after the commit: a role change inside an outer unit that then throws leaves the
  cache and the generation unchanged and raises no `AdminPermissionsChanged`.
- **Two hosts, write after revoke.** Host B caches an admin's set (a page render). Host A removes
  the permission. The next write of that admin on host B, before the cache lifetime, is denied.
  A page render on host B in the same window is still allowed (accepted, decision Q5).
- **Invitation accept.** An invite with a role is created by a SuperAdmin; then the inviter loses
  SuperAdmin (or is deactivated, after #4): the accept fails with the uniform message and gives no
  role. With the inviter unchanged, the accept works. (Service-level test in #5; #4 adds the
  page-level test.)
- **Last SuperAdmin outside a unit.** `EnsureNotLastSuperAdminAsync` without an active unit
  throws `InvalidOperationException`.
- **Code role name reserved.** With `o.AddRole("Support", ...)` and no sync yet, creating a
  custom role "support" fails (E11).
- **Host default policy.** Scenario `jwt` of the core plan with `DefaultPolicy` = JWT-only: an
  admin with the permission opens an `[AdminPermission]` page (200), so the host policy is not
  combined in.
- **Concurrency.** Two editors with the same `version`: the second save fails with the
  concurrency error.

## 9. Spike

Half a day before the first code PR. Results go into this file.

| ID | Point to confirm on .NET 10 | Fallback |
|---|---|---|
| P1 | `IAuthorizationRequirementData` on a component attribute works for endpoint authorization of `MapRazorComponents` pages, `AuthorizeRouteView` and `AuthorizeView`; with `Policy = "AdminKit"` the host's `DefaultPolicy` is not combined into the page policy | Prefix policy provider that delegates other names (section 4) and a start check |
| P2 | `AuthorizeRouteView` uses the admin's own cascading `Task<AuthenticationState>` from the core plan, also when the host calls `AddCascadingAuthenticationState()` | Own route view that calls the evaluator |
| P3 | The .NET 10 `NotFoundPage` and the access-denied route work with `AuthorizeRouteView`; the cookie `AccessDeniedPath` is relative to the branch path base, as `LoginPath` | Set the access-denied path in `OnRedirectToAccessDenied` |
| P4 | `SELECT ... FOR UPDATE` through EF Core in the unit of work transaction (`FromSql` on `roles`) | Raw `NpgsqlCommand` on the unit's connection |

### Spike results (.NET SDK 10.0.403, runtime 10.0.14, PostgreSQL 18)

| ID | Result | Consequence |
|---|---|---|
| P1 | **Partly.** Endpoint authorization reads `IAuthorizationRequirementData` (the authorization middleware collects it from the endpoint metadata), and with `Policy = "AdminKit"` the host `DefaultPolicy` is not combined (integration test with a JWT-only default policy that needs `sub`: the admin page opens). `AuthorizeRouteView` (and `AuthorizeView`) do **not** read it: `Microsoft.AspNetCore.Components.Authorization` has no reference to the interface, and a bUnit test with a failing requirement handler rendered the page (the same requirement inside the named policy denied it) | The attribute stays as planned. The router uses the P2 fallback, an own route view (`AdminRouteView`) that calls the evaluator; no policy provider is replaced. `AdminAuthorizeView` calls `IAdminAuthorization` directly |
| P2 | Not needed: the own route view reads the principal of `AdminAuthenticationState`, not a cascading value. The admin's cascading value still wins over a host `AddCascadingAuthenticationState()` (core test) | None |
| P3 | Yes. `NotFoundPage` works with the own route view (the not-found page is `[AllowAnonymous]`). `AccessDeniedPath = "/access-denied"` is relative to the branch path base like `LoginPath` (tests with `/admin` and `/app/admin`) | None |
| P4 | Yes. `FromSql($"... FOR UPDATE")` on a context from `AdminDbContextFactory` in a unit holds the row lock: a second connection gets `55P03` with `lock_timeout` | PR 3 uses `FromSql` |

## 10. Risks

- **R1: a host module handler that does not check.** A Blazor event handler in a host module can
  call a host service without `EnsurePermissionAsync`. AdminKit cannot enforce this. Controls:
  the action runner (#7) checks for actions; the module guide says it; the deny matrix covers
  pages and endpoints, not free handlers.
- **R2: up to 10 seconds of stale visibility on other instances** after a role change: pages,
  menu and buttons. Writes are denied at once on every instance, because they read the database
  (decision Q5).
- **R3: sign-out on assignment change.** ADR-0004 changes the stamp on a role change, so the
  admin signs in again. Friction is accepted for safety; see Q4.
- **R4: lazy sync.** A database that is down at the first check gives no code-role permissions
  until a later sync works. Built-in roles still work. A log error shows it.
- **R5: a removed module** leaves permission rows that grant nothing. If the module comes back,
  its permissions come back in the custom roles that kept them. The editor shows them as
  unknown until the module is there.
- **R6: the order with #4** (FK to `admins`, the stamp seam, `is_active` in the set query).
  Covered by seams with no-op defaults and Q7.
- **R7: per-check query cost.** One indexed query per admin per 10 seconds per instance for
  views, plus one per write unit. Fine for admin traffic.
- **R8: `AdminForbiddenException` in a Blazor event handler.** An exception that a handler does
  not catch ends the circuit or shows the error UI. Mitigation in PR 4: the layout's
  `ErrorBoundary` handles `AdminForbiddenException` on its own: `MissingPermission` shows a
  message and checks the page again; `MfaRequired` goes to the step-up page; the circuit stays.
  #7's action runner catches it before the boundary. A bUnit test throws it from a button.
- **R9: `[AdminAnyAdmin]` on module pages.** The attribute is public, so a module could put it on
  any page and skip the permission model. Mitigation: the page scanner accepts `[AdminAnyAdmin]`
  only on types in the `AdminKit` assembly (dashboard, access-denied, not-found, own profile);
  on a module page it fails the start with the type name. If a module needs a page for every
  admin later, that is a new decision.
- **R10: code-role version skew in a rolling deploy.** Old and new instances have different
  `o.AddRole` sets. Each process syncs once, so an old instance that starts during the deploy can
  set the old permissions again until the next new instance starts. Mitigation: the guide (#10)
  says to run `admin-kit migrate` (which syncs) as the deploy step and not to restart old
  instances during the deploy. Later, if needed: store a code-roles revision and skip a sync from
  an older revision.

## 11. PR split

1. **Spike** P1 to P4 (no PR to `main`); results in this file.
2. **PR 1: registry and check.** `AdminBuiltInRoles`, `IAdminAuthorization`,
   `AdminForbiddenException`, the attributes, registry and validation, evaluator, handler,
   cache with the generation counter and the two read paths, the after-commit callback on the
   unit of work, `AuthorizeRouteView`, access-denied page, `[AdminAnyAdmin]` on the shell pages, page
   scanner for the `AdminKit` assembly, menu filtering, migration `Roles` with the seed rows,
   built-in sets. Deny-matrix helper and its first cases. Admins get roles by direct inserts in
   the tests.
3. **PR 2: code roles.** `o.AddRole`, validation, sync (lazy, CLI, startup), advisory lock,
   removed and conflict cases.
4. **PR 3: role management.** Role and assignment services, rules E1–E11, last-SuperAdmin lock,
   stamp and audit seams, `AdminPermissionsChanged`, escalation and concurrency tests.
5. **PR 4: UI.** Roles pages, permission picker, role picker for #4, `AdminAuthorizeView`,
   layout re-check, bUnit tests. Closes #5.

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry, `PublicAPI.Unshipped.txt`
lines, `docs/architecture.md` updated where this plan adds a detail (`SuperAdminOnly`, the new
columns, the cache lifetime, the sync rules, rules E1–E11, the `admins.roles.assign` audit
action).

## 12. Decisions (maintainer answers in the plan review)

| # | Question | Decision |
|---|---|---|
| Q1 | Who manages roles and assignments in 0.1 | SuperAdmin only: `roles.manage`, `admins.manage`, `settings.manage` are `SuperAdminOnly`. E4–E7 are built and tested now, so opening these permissions to custom roles later is a small change |
| Q2 | A code role is removed from code | Fail closed: no permissions, assignments kept, `code_removed_at` set; a SuperAdmin deletes or converts it |
| Q3 | A code role has the name of an existing custom role | Skip the code role and log an error; the roles page shows a warning. Also E11 reserves the names of the declared code roles, so a UI role cannot take such a name before the first sync |
| Q4 | Security stamp on an assignment change | Keep the stamp change (ADR-0004); the admin signs in again. The live check, not the stamp, gives the immediate effect |
| Q5 | Invalidation on other instances | 10-second cache lifetime, internal constant, only for views (router, menu, `AdminAuthorizeView`). Writes and the E4–E7 sets read the database in the transaction (section 4) |
| Q6 | Delete a custom role that is assigned | Refuse, and show the number of admins |
| Q7 | Who adds the FK `admin_roles.admin_id → admins.id` | The PR (#4 or #5) that merges second |

No open questions at the moment.

## Deviations in PR 1

- Router: own route view instead of `AuthorizeRouteView` (spike P1).
- `NotFound` keeps `[AllowAnonymous]` (core decision: an unknown path gives 404, not a redirect to
  the login page). The page scanner accepts `[AllowAnonymous]`, like `[AdminAnyAdmin]`, only on
  AdminKit pages, and rejects a plain `[Authorize]` on an admin page.
- The error boundary for `AdminForbiddenException` (planned for PR 4) and `AdminAuthorizeView`
  without the re-render on `AdminPermissionsChanged` (PR 3 and PR 4) are in PR 1.
- MFA: endpoint authorization reads `amr` from the principal; `IAdminAuthorization`, the router,
  the menu and `AdminAuthorizeView` read `IAdminContext.IsMfaSession`, which stays `false` until
  #4 PR 2. Until then those paths deny every sensitive permission (fail closed).
- An admin ID that is not a GUID has no roles (it passes `[AdminAnyAdmin]` only).
- The deny matrix covers pages; admin endpoints come with #7. A test module assembly
  (`tests/AdminKit.TestModule`, internal hook `AdminKitTestModule`) gives it permission pages
  until the module API.
- Q7: #4 PR 1 merged first, so this PR adds the foreign key `admin_roles.admin_id → admins.id`
  (cascade), the `is_active` filter in the set query, and replaces the #4 seam
  `IAdminSuperAdminRole` (every active admin counted as SuperAdmin) with an implementation on
  `admin_roles`. The `Roles` migration gives the SuperAdmin role to every admin without a role
  row, so admins created before it keep their access.

## Deviations in PR 2

- No audit entry `roles.sync` yet: the audit hook `IAdminRoleAuditHook` comes with the other seams
  in PR 3. The sync logs its result (inserted, updated, removed, not applied).
- A change of only the name case of a code role (`Support` to `support`) updates the stored name
  (`version + 1`).
- The lazy sync runs before the grant read of every uncached check until it succeeds once, so a
  check also syncs for an admin without code roles. A sync started inside another unit of work
  runs in its own unit (execution flow suppressed), so a rollback of the caller does not undo it.
- `ApplyMigrationsOnStart`: a failed sync stops the start, as a failed migration does.
  `admin-kit migrate` prints a warning on standard error for each name clash and still exits 0.
- The sync uses the runtime connection, also after a migration with
  `MigrationsConnectionString`.
- E11 (code role names reserved for UI roles) is in PR 3 with the other rules; the name check on
  start covers the code side.
- Review fix (R10): new table `code_role_sync` (migration `CodeRoleSync`) with the start time of
  the process of the last writing sync and a hash of its set. A sync from a process that started
  before it only reads (warning when the sets differ). This also covers a running old instance
  whose first check comes after the new deploy. A late (re)start of an old instance stays a risk.
- Review fix (R4): one lazy sync try at a time, shared by every check and detached from the
  caller (own unit, no caller token). A check waits for it at most 2 seconds, then goes on without
  the code roles; after a failure no check tries again for 10 seconds. A set read without the code
  roles is not cached and not kept in the unit memo, so the next check tries again.
- Inside a unit of work the wait has the same limit. The caller holds its transaction while it
  waits; if the sync waits on a lock of that transaction, the caller goes on after 2 seconds, ends
  its unit, and the sync completes. So there is no deadlock, only a delay and one denial of the
  code roles for that check.
- **Note for PR 3.** A lazy sync started by a check inside a caller's unit runs on a second
  connection. If that unit has an open (uncommitted) insert of a custom role with the name of a
  declared code role, the sync waits on the unique index of `normalized_name` while the caller
  waits for the sync until the 2-second wait limit (no deadlock, but a delay and a false denial of
  the code roles). The role service must check
  E11 (reserved code role names) and call `EnsurePermissionAsync` (which runs the sync) before it
  writes the role, and it must not write a role with a reserved name.

## Deviations in PR 3

- Audit hook: `IAdminRoleAuditHook` has two methods, `OnRoleChangedAsync(AdminRoleChange)` and
  `OnRolesAssignedAsync(AdminRoleAssignmentChange)`, instead of one record with an optional admin
  ID. Both records carry the `AdminActor` (the sync passes `system:role-sync`), so the audit hook
  of #6 needs no `IAdminContext`. The sync now writes `roles.sync` (deferred from PR 2).
- `SetRolesAsync` takes the SuperAdmin row lock first, before E1, for every change (not only when
  SuperAdmin is in the change). Assignment changes run one at a time and every check reads the
  commits before it (also a parallel removal of the caller's own SuperAdmin role). Admin traffic
  is low, so the serialization costs nothing in practice.
- Errors: E1 and E4 to E8 throw `AdminForbiddenException` (`MissingPermission`; E4 to E7 name the
  missing permission, E8 names `admins.manage`). E2, E3, E9, E10, E11, not found and a stale
  version throw `AdminRoleException` with an `AdminRoleError` code (and the count for E10); PR 4
  maps the codes to the texts in `AdminKitStrings.resx`.
- E2 for convert: only a code role with `code_removed_at` can be converted
  (`NotRemovedFromCode` otherwise). Delete of such a role is allowed (decision Q2) and E10 still
  applies (its assignments stay until a SuperAdmin removes them).
- E5 compares the effective set of the role (registered, not SuperAdmin only), so a stored
  permission of a removed module does not block an edit; the edit removes it.
- Delete locks the role row (`FOR UPDATE`) before it counts the assignments, so a parallel
  assignment cannot slip in between the count and the delete.
- `AdminRoleSummary` and `AdminRoleDetails` also give `CodeRoleConflict` (a custom role with the
  name of a declared code role) for the warning of the roles page.
- Review fixes: convert applies E11 against the code role names declared in the process (a role
  declared in code again but not synced yet is not converted). The lock order for #4 (SuperAdmin
  row before the admin row) is in the XML docs of `IAdminRoleAssignmentService` and in
  `docs/architecture.md`.
- `AdminPermissionsChanged` is a singleton with an `EventHandler<AdminRoleEvent>`; it clears the
  cache before it notifies. The layout and `AdminAuthorizeView` subscribe in PR 4.

## Deviations in PR 4

- Permission picker: it lists only the permissions that the caller may give (registered, not
  SuperAdmin only, in the caller's set) instead of showing the others disabled. The list comes
  from the new internal `IAdminRoleService.GetGrantablePermissionsAsync` (E1, then the caller's
  set from the database). A custom role that stores a registered permission outside that list
  opens read-only with a note that names it (E5 refuses its save and delete), so the form never
  drops a permission or loses edits. Stored permissions that give nothing (not registered, or
  SuperAdmin only) show in a note; a save removes them.
- Role picker: the new internal `IAdminRoleAssignmentService.ListAssignableAsync` gives every role
  with an `Assignable` flag (E6 and E8 by the caller's set from the database), so the picker
  needs no permission data. The picker is a C# component (a `.razor` type is public).
- `/roles/new` and `/roles/{id}` are one page type (`RoleEditor`) with two routes; the deny matrix
  has a case for each route (and for a built-in role and an unknown ID).
- Layout re-check: `AdminRouteView` (not the layout) subscribes to `AdminPermissionsChanged`,
  because it knows the page type. A denied page shows the access-denied content in place (as for a
  denied navigation), not a navigation to `/access-denied`. After an `AdminForbiddenException` the
  error boundary asks for a check from the database (scoped `AdminPageCheck`).
- `MfaRequired` in the error boundary: no step-up page exists yet (#4 moved `/step-up` to a later
  PR), so the boundary shows the message, a hint to sign in again with the authenticator code and
  a sign-out link. #4 replaces them with a redirect to `/step-up?ReturnUrl=...`.
- The menu (`AdminNavMenu`) also filters again after `AdminPermissionsChanged`.
- `AdminAuthorizeView` and `AdminNavMenu` implement `IDisposable` (new public API lines).
- Registry unit tests that built a registry without the built-in permissions now include them:
  the AdminKit assembly scan finds the new `roles.manage` pages.

## Revision log

- Round 2 (plan review CHANGES, no blocking item): two read paths, database in a unit and cache
  for views only (section 4); after-commit callback on the unit of work and a cache generation
  counter; invitations checked again at accept against the inviter
  (`EnsureInviterCanAssignAsync`); `EnsureNotLastSuperAdminAsync` throws without an active unit;
  E11 reserves the declared code role names; `[AdminPermission]` sets `Policy = "AdminKit"`
  (spike P1); new tests for each; risks R8 to R10; Q1 to Q7 recorded as decisions.
