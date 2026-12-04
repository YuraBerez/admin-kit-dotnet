# Architecture

AdminKit is an embeddable admin panel for ASP.NET Core backends. The host adds it with two calls:

```csharp
builder.Services.AddAdminKit(o =>
{
    o.UseNpgsql(builder.Configuration.GetConnectionString("Main")!);
    o.AddUserStore<CustomerStore>();
    o.AddModule<SupportModule>();
});

app.MapAdminKit("/admin");
```

The admin runs in the host process, next to the host's own API. It has its own admin accounts,
its own sign-in, its own tables (schema `admin`) and its own UI. It reaches the host's data only
through contracts that the host implements (`IAdminUserStore`, modules, registered entities).

## Goals and non-goals

| Goals (0.x) | Non-goals |
|---|---|
| Add an admin to an existing backend with two calls and one migration step | A separate admin service or a hosted (SaaS) admin |
| Admin accounts separate from app users, with MFA and lockout | Single sign-on for admins (OIDC, SAML) in 0.x (see "Open questions") |
| Permission-based roles: built-in and custom | Row-level or tenant-level data security; multi-tenant admins |
| Append-only audit of every admin write action | A general-purpose reporting or BI tool |
| Manage app users of several types through host-implemented stores | Read or set app user passwords, tokens or secrets |
| One module API for built-in and third-party modules | A plugin system that loads assemblies at run time |
| Subscriptions and access on top of StoreBilling (App Store, Google Play, Stripe) | Create or edit products in App Store Connect, Google Play Console or Stripe |
| Entity CRUD from code registration (v0.4) | A visual schema designer or code generation |
| PostgreSQL | Other databases |

## Packages

```text
                 host application (users, domain data, own API and auth)
   implements IAdminUserStore · writes IAdminModule · calls AddAdminKit / MapAdminKit
┌──────────────────────────────────┴───────────────────────────────────┐
│ AdminKit.Abstractions — framework reference Microsoft.AspNetCore.App │
│  IAdminModule · IAdminModuleBuilder · IAdminUserStore · permissions  │
│  IAdminAuthorization · IAdminAuditLog · IAdminEventBus · events      │
└──────────────────────────────────┬───────────────────────────────────┘
┌──────────────────────────────────┴───────────────────────────────────┐
│ AdminKit — Razor Class Library                                       │
│  AddAdminKit · MapAdminKit · shell (layout, menu, dashboard)         │
│  admin auth (cookie, TOTP, lockout, setup) · roles · audit           │
│  users module · wrapper components · AdminKitDbContext (schema admin)│
│  deps: MudBlazor, Npgsql.EntityFrameworkCore.PostgreSQL (ADR-0008)   │
└───────────────┬──────────────────────────────────────┬───────────────┘
┌───────────────┴───────────────────┐ ┌────────────────┴──────────────────┐
│ AdminKit.Identity                 │ │ AdminKit.StoreBilling (v0.2)      │
│ IAdminUserStore over              │ │ products → entitlements → features│
│ UserManager<TUser>                │ │ grants, purchases tab, inbox view │
│ deps: Abstractions only           │ │ deps: AdminKit, StoreBilling      │
└───────────────────────────────────┘ └───────────────────────────────────┘
```

All packages ship with the same version number. Later packages (feature flags, remote config,
A/B tests, see #15) use the same module API.

| Version | Scope | Issues |
|---|---|---|
| 0.1 | Core, admin auth, roles, audit, module API, users module, Identity adapter, sample | #1–#11 |
| 0.2 | `AdminKit.StoreBilling`: App Store and Google Play | #12 |
| 0.3 | Stripe subscriptions and one-time purchases in the same module | #13 |
| 0.4 | Entity CRUD from code registration | #14 |
| later | Feature flags, remote config, A/B tests | #15 |

## Runtime picture

```text
                         HTTPS
                           │
┌──────────────────────────┴────────────────────────────────────────────┐
│ host process                                                          │
│  host middleware (forwarded headers, exceptions, HTTPS, CORS, ...)    │
│        │                                                              │
│        ├── /admin/** ──► AdminKit branch (app.Map("/admin"))          │
│        │     security headers (CSP, frame-ancestors, HSTS)            │
│        │     optional host and IP allowlist                           │
│        │     authentication: scheme "AdminKit" (cookie, path /admin)  │
│        │     antiforgery · rate limit on sign-in                      │
│        │     static assets · Razor components · Blazor hub            │
│        │     admin endpoints of modules (cookie + permission)         │
│        │                                                              │
│        ├── /api/** ──► host endpoints (host scheme, for example JWT)  │
│        └── client endpoints of modules (mapped by the host,           │
│            under the host's own auth policies)                        │
│                                                                       │
│  DI: AdminKitDbContext · module DbContexts · IAdminUserStore per type │
└──────────────────────────┬────────────────────────────────────────────┘
                           │ one connection string, two schemas
                ┌──────────┴──────────┐
                │ PostgreSQL          │
                │  host schema(s)     │
                │  admin (AdminKit)   │
                └─────────────────────┘
```

- `MapAdminKit(prefix)` creates a pipeline branch. The admin middleware (headers, scheme,
  antiforgery) applies only inside the branch. The host's own endpoints do not change.
- The admin never sets the default authentication scheme. Every admin endpoint and component
  names the `AdminKit` scheme explicitly. So a host that uses JWT bearer as its default scheme
  keeps working (#3).
- Blazor Interactive Server keeps a SignalR circuit per browser tab. With more than one instance,
  the host needs sticky sessions (or a SignalR service) for the admin path, and shared Data
  Protection keys for the cookie.

## Request and auth flow

1. The browser requests `/admin/users`. The branch adds security headers and checks the optional
   host and IP allowlist.
2. The `AdminKit` cookie handler authenticates the request. The cookie has `Path=/admin`,
   `HttpOnly`, `Secure`, `SameSite=Strict`, a short sliding lifetime and a security stamp.
3. No valid cookie: a redirect to `/admin/login`. The login page checks the password, the lockout
   state and then TOTP. An admin who must use MFA and has no TOTP yet goes to enrollment first.
4. Valid cookie: the principal holds the admin ID and the security stamp, not the permissions.
   `IAdminAuthorization` reads the current permission set of the admin from the database (short
   in-memory cache, cleared on a role change). So a role change takes effect without a restart
   and without a new sign-in.
5. The page has `[AdminPermission("users.customer.read")]`. The router checks it before render.
   The menu shows only items that the admin can open. A hidden menu item is never the only check.
6. The page opens the Blazor circuit (`/admin/_blazor`). The circuit revalidates the security
   stamp every few minutes. A deactivated admin or a "sign out everywhere" ends the circuit.
7. Every action (button, row action, admin endpoint) calls `IAdminAuthorization` again at the
   moment of the action. It does not trust the state at render time.
8. A write action writes an audit entry in the same database transaction as its own change, when
   both are in the admin schema. For a change in the host (through a store), the audit entry is
   written after the store call returns, with the result.
9. After the commit, the action publishes events (`UserBlocked`, `AccessGranted`) on the
   in-process event bus.

## Data model (schema `admin`)

Table and column names use `snake_case`. All times are `timestamptz` in UTC. IDs are `uuid`
(version 7) unless noted.

| Table | Purpose | Key columns |
|---|---|---|
| `admins` | Admin accounts | `id`, `email`, `normalized_email` (unique), `display_name`, `password_hash`, `security_stamp`, `totp_secret` (encrypted with Data Protection), `mfa_enabled`, `access_failed_count`, `lockout_end`, `is_active`, `created_at`, `last_sign_in_at` |
| `admin_recovery_codes` | MFA recovery codes | `admin_id`, `code_hash`, `used_at` |
| `admin_invitations` | Invite links | `id`, `email`, `role_ids`, `token_hash`, `expires_at`, `created_by`, `accepted_at` |
| `setup_tokens` | One-time token for the first SuperAdmin | `token_hash`, `expires_at`, `used_at` |
| `roles` | Built-in and custom roles | `id`, `name` (unique), `description`, `kind` (`built_in`, `code`, `custom`), `updated_at`, `version` |
| `role_permissions` | Permissions of a custom or code role | `role_id`, `permission` |
| `admin_roles` | Role assignment | `admin_id`, `role_id` |
| `audit_entries` | Append-only audit | `id` (`bigint` identity), `occurred_at`, `actor_id`, `actor_name` (copy at write time), `ip`, `action`, `module`, `target_type`, `target_id`, `before` (`jsonb`), `after` (`jsonb`), `reason`, `correlation_id` |
| `settings` | Admin and module settings | `key`, `value` (`jsonb`), `updated_at`, `updated_by` |
| `segments` | Saved user segments | `id`, `name`, `user_type`, `rule` (`jsonb`) |

Rules:

- Built-in roles have no rows in `role_permissions`. Their permission sets come from code at
  start, so a new module permission reaches them without a migration.
- `audit_entries` is append-only. A trigger rejects `UPDATE`, and rejects `DELETE` of rows newer
  than the configured retention. The retention job writes its own audit entry.
- Secrets (password hashes, TOTP secrets, token hashes) never go to `audit_entries` or to logs.
- A package that stores data owns its own `DbContext`, migrations and migrations history table
  in schema `admin`, with a table prefix (for example `billing_` for `AdminKit.StoreBilling`).
  See ADR-0003.

`AdminKit.StoreBilling` (v0.2) adds: `billing_products` (store, product ID, display name),
`billing_entitlements`, `billing_product_entitlements`, `billing_entitlement_features`,
`billing_grants` (user type, user ID, entitlement, starts, ends, reason, granted by, revoked at,
revoked by). The exact shape follows the StoreBilling entitlements model
([store-billing-dotnet#37](https://github.com/YuraBerez/store-billing-dotnet/issues/37)).

Migrations are forward-only. A shipped migration never changes. The host applies them with a
startup option or with a command of the host's own executable:

```csharp
// Program.cs
if (await app.RunAdminKitCommandsAsync(args)) return; // "admin-kit migrate", "admin-kit create-superadmin"
```

```text
dotnet MyApi.dll admin-kit migrate
dotnet MyApi.dll admin-kit create-superadmin --email owner@example.com
dotnet MyApi.dll admin-kit setup-token --expires 30m
```

## Module API

Every module, built-in or not, uses this API. The users, audit, roles and admins pages are
modules too. Signatures are a sketch; issue #7 sets the final shape.

```csharp
public interface IAdminModule
{
    string Id { get; }            // "users", "billing"; lowercase, unique
    string DisplayName { get; }
    void Configure(IAdminModuleBuilder module);
}

public interface IAdminModuleBuilder
{
    IServiceCollection Services { get; }

    // Permissions: "<module>.<resource>.<verb>", for example "billing.grants.create".
    IAdminModuleBuilder AddPermission(string name, string description,
        AdminBuiltInRoles grantTo = AdminBuiltInRoles.Admin, bool sensitive = false);

    // Pages and menu. A page has [AdminPermission("...")] or a permission here.
    IAdminModuleBuilder AddPage<TComponent>(string route, string permission) where TComponent : IComponent;
    IAdminModuleBuilder AddMenuItem(AdminMenuItem item);

    // Actions on a target: an app user (AdminUserRef) or a registered entity (v0.4).
    IAdminModuleBuilder AddAction<TTarget>(AdminActionDefinition<TTarget> action);

    // UI slots.
    IAdminModuleBuilder AddUserTab<TComponent>(string title, string permission, string? userType = null)
        where TComponent : IComponent;
    IAdminModuleBuilder AddDashboardWidget<TComponent>(string title, string permission, int order = 0)
        where TComponent : IComponent;

    // Endpoints.
    IAdminModuleBuilder MapAdminEndpoints(Action<IEndpointRouteBuilder> map);  // in the admin branch, cookie + permission
    IAdminModuleBuilder MapClientEndpoints(Action<IEndpointRouteBuilder> map); // for app clients, under host auth

    // Events and segments.
    IAdminModuleBuilder AddEventHandler<TEvent, THandler>()
        where TEvent : IAdminEvent where THandler : class, IAdminEventHandler<TEvent>;
    IAdminModuleBuilder AddSegmentAttributes(string userType, params AdminAttribute[] attributes);
}

[Flags]
public enum AdminBuiltInRoles { None = 0, Admin = 1, Manager = 2 } // SuperAdmin has every permission

public sealed record AdminMenuItem(string Title, string Route, string Permission,
    string? Group = null, string? Icon = null, int Order = 0);

public sealed record AdminActionDefinition<TTarget>(
    string Id, string Title, string Permission,
    Func<AdminActionContext<TTarget>, CancellationToken, Task<AdminActionResult>> RunAsync,
    bool Bulk = false, bool RequiresConfirmation = false, bool RequiresReason = false);
// The action runner checks the permission, asks for confirmation and reason, writes the audit
// entry and publishes events. Module code does not repeat these steps.
```

Cross-cutting services that modules use:

```csharp
public interface IAdminAuthorization
{
    Task<bool> HasPermissionAsync(string permission, CancellationToken ct = default);
    Task EnsurePermissionAsync(string permission, CancellationToken ct = default); // throws AdminForbiddenException
}

public interface IAdminAuditLog
{
    // Actor, time, IP and correlation ID come from the current admin context.
    Task WriteAsync(AdminAuditEntry entry, CancellationToken ct = default);
}

public sealed record AdminAuditEntry(string Action, string TargetType, string? TargetId,
    object? Before = null, object? After = null, string? Reason = null);

public interface IAdminEvent;
public interface IAdminEventHandler<in TEvent> where TEvent : IAdminEvent
{
    Task HandleAsync(TEvent e, CancellationToken ct);
}
public interface IAdminEventBus
{
    Task PublishAsync<TEvent>(TEvent e, CancellationToken ct = default) where TEvent : IAdminEvent;
}

public sealed record UserBlocked(string UserType, string UserId, string Reason) : IAdminEvent;
```

The host registers modules on the options: `o.AddModule<SupportModule>()`. Packages add an
extension method: `o.AddStoreBilling(b => ...)`. Endpoints for app clients are mapped by the
host, so the host chooses the path and the auth:

```csharp
app.MapAdminKitClientEndpoints("/api/admin-kit").RequireAuthorization(); // host policy
```

### App users

The host implements one store per user type (ADR-0007). The admin never sees passwords or
tokens. The host creates and sends every confirmation and reset message.

```csharp
public interface IAdminUserStore
{
    AdminUserType Type { get; } // Key ("customer"), DisplayName, Fields, Capabilities

    Task<AdminPage<AdminUserSummary>> SearchAsync(AdminUserQuery query, CancellationToken ct);
    Task<AdminUserDetails?> FindAsync(string userId, CancellationToken ct);
    Task<AdminResult> UpdateProfileAsync(string userId, IReadOnlyDictionary<string, object?> changes,
        CancellationToken ct);
    Task<AdminResult> RequestEmailChangeAsync(string userId, string newEmail, CancellationToken ct);
    Task<AdminResult> SendPasswordResetAsync(string userId, CancellationToken ct);
    Task<AdminResult> SetBlockedAsync(string userId, bool blocked, string reason, CancellationToken ct);
}
```

`Capabilities` says which actions the store supports. The UI hides the others, and the action
runner rejects them. The users module declares permissions per type:
`users.<type>.read`, `.edit`, `.change_email`, `.reset_password`, `.block`.
`AdminKit.Identity` gives a ready store over `UserManager<TUser>` for any `TUser`.

## Security model

### Principles

- Admin identities are separate from app identities: other table, other scheme, other cookie.
- Deny by default. Every page, action and admin endpoint needs a permission. There is no
  "authenticated is enough" level, except the admin's own profile and sign-out.
- One check (`IAdminAuthorization`) for pages, components, actions and endpoints. It reads
  current data, not claims frozen at sign-in.
- Every write is audited. Secrets never leave the store that owns them.
- MFA (TOTP) is required for every admin whose roles hold a sensitive permission. SuperAdmin and
  Admin hold sensitive permissions, so MFA is required for them.
- An admin can give only permissions that the admin holds. Only SuperAdmin manages admins and
  roles. The last active SuperAdmin cannot be removed or deactivated.

### Threats (admin embedded next to a public API)

| # | Threat | Control |
|---|---|---|
| T1 | The admin path is reachable from the internet, so attackers find it and try passwords | Lockout, rate limit on sign-in, MFA, uniform errors (no account enumeration). Optional `RequireHost` (separate host name) and IP allowlist |
| T2 | Scheme confusion: an app JWT opens an admin page, or the admin cookie calls the host API | The admin never sets the default scheme; admin policies name `AdminKit`; the cookie has `Path=/admin`. Integration tests check both directions |
| T3 | The host's global middleware or fallback policy changes admin behavior (for example a fallback policy that needs JWT) | `MapAdminKit` validates the pipeline on start where it can; the getting-started guide lists the required order |
| T4 | Cross-site request forgery, including cross-site WebSocket hijacking of the Blazor hub | `SameSite=Strict`, antiforgery on forms and admin endpoints, `Origin` check on the hub |
| T5 | Stored XSS: app users control their names and profile text, and the admin renders them | Razor encoding only; no `MarkupString` on data; strict CSP with nonces; `frame-ancestors 'none'` |
| T6 | Privilege escalation through roles (an Admin grants SuperAdmin permissions) | Grant only held permissions; admin and role management only for SuperAdmin; built-in roles read-only; audit of every role change |
| T7 | Stale access in a long Blazor circuit after a role change or deactivation | Check at action time; security stamp revalidation of the circuit; "sign out everywhere" changes the stamp |
| T8 | Session theft | `HttpOnly`, `Secure`, short sliding expiry, absolute expiry, `__Secure-` cookie name, HSTS |
| T9 | Bootstrap abuse: a leaked setup token creates a SuperAdmin | Single-use, hashed, short expiry, disabled when an active SuperAdmin exists, never written to logs |
| T10 | Secrets in audit or logs (passwords, reset tokens, store keys) | Redaction by attribute and by name; stores return no secrets; tests on the redaction |
| T11 | Audit tampering by an admin or a module | Append-only table with a trigger; no update API; `audit.read` is read-only |
| T12 | Insecure direct object reference through client endpoints of modules | Client endpoints run under the host's auth and return only data for the current app user; never admin data |
| T13 | Mass assignment in entity CRUD (v0.4) | Only fields registered in code can be edited; server-side validation |
| T14 | A third-party module is malicious or careless | Modules run with full process trust. This is documented. Use only modules that you trust |
| T15 | Denial of service through many Blazor circuits | Circuit limits and timeouts; sign-in required before a circuit opens |
| T16 | Brute force of MFA codes and recovery codes | Codes count toward lockout; a TOTP code is accepted once; recovery codes are hashed and single-use |

## Extension and versioning policy

- SemVer. All packages have the same version. Before 1.0, a minor version may break the API;
  every break is in `CHANGELOG.md`.
- `Microsoft.CodeAnalysis.PublicApiAnalyzers` tracks the public API of every package
  (ADR-0009).
- Public API: the abstractions, the options, `AddAdminKit`, `MapAdminKit`, the wrapper
  components and their parameters. Not public API: markup, CSS, page layout, MudBlazor types.
  No public signature exposes a MudBlazor type (ADR-0002).
- The database schema belongs to AdminKit. Hosts must not write to schema `admin`. A schema
  change is a migration in a minor or major version, never in a patch.
- A new extension point is added to `IAdminModuleBuilder`, never as a new member on
  `IAdminModule`, so a module from an earlier version still compiles.
- A new dependency needs an ADR (ADR-0008).

## Testing strategy

| Level | Tools | What |
|---|---|---|
| Unit | xUnit | Permission resolution, built-in role sets, redaction, TOTP against the RFC 6238 test vectors, options validation |
| Components | bUnit | Wrapper components; a component without the permission does not render its action |
| Integration | `WebApplicationFactory` + Testcontainers PostgreSQL | A test host with JWT bearer for its API and Identity for app users. Sign-in, lockout, MFA, setup token, invitations, migrations from an empty database |
| Deny matrix | Integration | For every registered page, action and admin endpoint: a caller without the permission is denied (#5) |
| Security | Integration | Scheme isolation both ways (T2), cookie flags, CSP and other headers, antiforgery, audit append-only trigger |
| Migrations | Integration | No pending model changes; migrations apply on an empty database and again with no changes |

Tests use `TimeProvider` fakes for lockout, expiry and TOTP time steps. CI runs them on every
pull request (#1).

## Decisions

| Topic | Decision | ADR |
|---|---|---|
| Hosting model | Embedded in the host, shipped as a Razor Class Library | [0001](adr/0001-embedded-razor-class-library.md) |
| UI | Blazor Interactive Server + MudBlazor behind wrapper components | [0002](adr/0002-blazor-server-mudblazor.md) |
| Storage | Own `AdminKitDbContext`, migrations and schema `admin`; PostgreSQL only | [0003](adr/0003-own-dbcontext-admin-schema.md) |
| Admin auth | Separate cookie scheme on the admin path; TOTP MFA; lockout; no open registration | [0004](adr/0004-separate-admin-auth-scheme.md) |
| Authorization | Permissions declared by modules; roles are permission sets | [0005](adr/0005-permission-based-rbac.md) |
| Extension | `IAdminModule`; built-in modules use the same API | [0006](adr/0006-module-api.md) |
| App users | One `IAdminUserStore` per user type, implemented by the host | [0007](adr/0007-user-stores-per-type.md) |
| Dependencies | What each package may reference | [0008](adr/0008-dependency-policy.md) |
| Versioning | Public API tracking and SemVer | [0009](adr/0009-public-api-tracking.md) |

## Open questions

1. **MFA for all admins.** The issue requires MFA for roles with sensitive permissions. Do we
   require it for every admin by default, with an option to relax it? Recommendation: yes.
2. **QR code for TOTP enrollment.** A QR code needs an encoder. Options: a small MIT package (a
   new dependency, ADR-0008) or show the key and the `otpauth://` link only in 0.1.
3. **Data Protection keys.** The host configures key storage today. Do we offer an option to keep
   the keys in schema `admin` (adds `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore`)?
4. **Event bus delivery.** In-process, after the commit, at most once. Is an outbox in schema
   `admin` needed before the feature flags and A/B test modules (#15)?
5. **Audit tamper evidence.** Is the append-only trigger enough, or do we add a hash chain?
6. **Admin API tokens.** Do admin endpoints need non-browser access (personal access tokens) in
   0.x, or only the cookie?
7. **Single sign-on for admins.** OIDC sign-in (for example a company identity provider) after
   0.x, or never?
8. **Admin UI language.** English only in 0.x, or localizable from 0.1?
9. **Entitlements source of truth (v0.2).** Who reads manual grants together with store
   purchases when the app checks access: `AdminKit.StoreBilling` or a StoreBilling storage
   package? Depends on [store-billing-dotnet#37](https://github.com/YuraBerez/store-billing-dotnet/issues/37).
10. **`AdminKit.Abstractions` split.** This document assumes a separate abstractions package, so
    that `AdminKit.Identity` and host libraries do not reference MudBlazor or EF Core. Confirm.
