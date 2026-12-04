# Implementation plan: core shell (#3)

- Issue: #3 (Core: `AddAdminKit` / `MapAdminKit`, shell and admin database)
- Status: APPROVED (plan review round 2). Spike done (section 13). PR 1 in progress.
- Fixed decisions: ADR-0001 to ADR-0010 and `docs/architecture.md`. This plan does not change
  them. Where the plan adds a detail that the documents do not give, it says so.

## 1. Scope

#3 lays the foundation that #4 to #9 build on. It adds no admin accounts, no sign-in pages, no
permissions and no module API.

| In #3 | Not in #3 (owner) |
|---|---|
| `AdminKit.Abstractions` project and package | `IAdminModule`, `IAdminModuleBuilder`, pages from module assemblies, the page-assembly scan (#7) |
| `AddAdminKit(o => ...)`, `AdminKitOptions` (database part only), options validation on start | Sign-in, logout, MFA, lockout, setup token, `create-superadmin`, `unlock` (#4) |
| `MapAdminKit(prefix)`: the pipeline branch, endpoint clearing, own routing, static web assets, Razor components, Blazor hub under the prefix | CSP, HSTS, `RequireHost`, IP allowlist, sign-in rate limit (#4) |
| Cookie scheme `AdminKit` and policy `AdminKit` (registered, deny by default, redirect to `{prefix}/login`) | The login page at `{prefix}/login` and the claims that #4 puts in the cookie (#4) |
| `IAdminContext` and `AdminActor` (actor from the `AdminKit` principal, IP, correlation ID) | `IAdminAuthorization`, `[AdminPermission]`, `[AdminAnyAdmin]`, menu filtering by permission (#5) |
| `IAdminUnitOfWork` (one connection and one transaction for AdminKit contexts) | `IAdminAuditLog`, `audit_entries` and its triggers (#6) |
| `AdminKitDbContext`, schema `admin`, history table `admin.__migrations_history`, first migration (table `settings`) | Tables `admins`, `roles` and the others (#4, #5, #6) |
| `RunAdminKitCommandsAsync(args)` with `admin-kit migrate [--grant-to <role>]`; `ApplyMigrationsOnStart` | `IAdminUserStore` and the users module (#8); `AdminKit.Identity` (#9) |
| Shell: root component, layout, navigation from an internal menu registry, dashboard, not-found page | Dashboard widgets and menu items from modules (#7) |
| Resources (`.resx`) for every shell string | Translations (non-goal in 0.x) |
| First wrapper component `AdminPage` (ADR-0010 check) | Other wrappers: table, form, dialog, action button (#5, #7, #8) |
| Test host project with scenarios; unit, bUnit and integration tests below | Sample host with Identity and modules, getting-started guide (#10) |

Why the cookie scheme is in #3 and not only in #4: #3 must prove that the admin works next to a
host with JWT bearer (no scheme conflict), and ADR-0004 says the Blazor hub requires the
`AdminKit` policy. Both need the scheme and the policy. #4 adds the pages that issue the cookie.
Until #4 merges, `{prefix}/login` returns 404. `main` is not released before #11, so this
intermediate state is not shipped.

## 2. Projects

```text
src/AdminKit.Abstractions/       NEW. Microsoft.NET.Sdk, FrameworkReference Microsoft.AspNetCore.App,
                                 no PackageReference (ADR-0008). PublicAPI.*.txt. Packed.
src/AdminKit/                    Razor Class Library. References AdminKit.Abstractions, MudBlazor,
                                 Npgsql.EntityFrameworkCore.PostgreSQL. NoWarn RS0041 (ADR-0010).
  Hosting/                       AddAdminKit, MapAdminKit, branch middleware, options, validation
  Data/                          AdminKitDbContext, entities, snake_case convention, unit of work
  Data/Migrations/               EF Core migrations (generated)
  Cli/                           RunAdminKitCommandsAsync, command parser, migrate command
  Shell/                         AdminApp, AdminRoutes, AdminLayout, AdminNavMenu, Dashboard, NotFound
  Components/                    public wrapper components (AdminPage in #3)
  Resources/                     AdminKitStrings.resx (+ internal marker class AdminKitStrings)
  wwwroot/                       adminkit.css
tools/AdminKit.DesignHost/       NEW. Not packed. Startup project for `dotnet ef` only:
                                 references AdminKit and Microsoft.EntityFrameworkCore.Design,
                                 holds IDesignTimeDbContextFactory<AdminKitDbContext>.
tests/AdminKit.TestHost/         NEW. Microsoft.NET.Sdk.Web, not packed. One host; a scenario
                                 setting selects its pipeline (section 9). Explicit namespaced Main,
                                 so its Program type does not clash with the sample's Program.
tests/AdminKit.Tests/            unit + bUnit
tests/AdminKit.IntegrationTests/ WebApplicationFactory + Testcontainers PostgreSQL
.config/dotnet-tools.json        NEW. dotnet-ef as a local tool (no package dependency).
```

- `Microsoft.EntityFrameworkCore.Design` goes only into `tools/AdminKit.DesignHost`. The EF tools
  need it in the startup project, not in the project that holds the migrations. So the
  `AdminKit` package gets no extra dependency (ADR-0008).
- `Microsoft.AspNetCore.Authentication.JwtBearer` goes only into `tests/AdminKit.TestHost`.
- `Directory.Build.props` already gives every `src/` project the package metadata and the public
  API analyzers. `AdminKit.Abstractions` needs only its two `PublicAPI` files.
- Migration command (documented in `CONTRIBUTING.md`):
  `dotnet ef migrations add <Name> --project src/AdminKit --startup-project tools/AdminKit.DesignHost --output-dir Data/Migrations`.
  EF Core generates `public partial class <Name> : Migration`. Change it to `internal` (EF Core
  finds internal migrations, spike S6), so it is not public API.

## 3. Public API

Every member gets XML docs and a `PublicAPI.Unshipped.txt` line.

### AdminKit.Abstractions

```csharp
namespace AdminKit;

/// The actor for authorization and audit in the current scope (request, circuit, job, CLI).
public interface IAdminContext
{
    AdminActor Actor { get; }
    bool IsMfaSession { get; }        // false in #3 (no amr claim yet); #4 fills it
    IPAddress? RemoteIp { get; }
    string CorrelationId { get; }
}

public sealed record AdminActor(string Id, string DisplayName, AdminActorKind Kind)
{
    public static AdminActor Anonymous { get; }           // sign-in pages before sign-in (#4)
    public static AdminActor System(string job);          // Id "system:<job>", for example "system:cli"
}

public enum AdminActorKind { Anonymous = 0, Admin = 1, System = 2 }

/// One connection and one transaction for every AdminKit DbContext in the scope.
public interface IAdminUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default);
}
```

`AdminActorKind` and `AdminActor.Anonymous` are a detail that the architecture sketch does not
give (it says "admin ID and display name, or a system actor"). They are needed because #4 audits
failed sign-ins before an actor exists.

### AdminKit

```csharp
namespace Microsoft.Extensions.DependencyInjection;
public static class AdminKitServiceCollectionExtensions
{
    /// Registers AdminKit. Throws InvalidOperationException when it is called twice.
    public static IServiceCollection AddAdminKit(this IServiceCollection services,
        Action<AdminKitOptions> configure);
}

namespace Microsoft.AspNetCore.Builder;
public static class AdminKitApplicationBuilderExtensions
{
    /// Maps the admin in its own pipeline branch under prefix. Call it before the host's
    /// UseAuthorization. Throws when AddAdminKit was not called, when it is called twice,
    /// or when prefix is not valid.
    public static IApplicationBuilder MapAdminKit(this IApplicationBuilder app, string prefix = "/admin");
}

namespace Microsoft.Extensions.Hosting;
public static class AdminKitHostExtensions
{
    /// Runs an "admin-kit ..." command when args start with "admin-kit" and returns true;
    /// the host then exits. Returns false for other args. Sets Environment.ExitCode.
    public static Task<bool> RunAdminKitCommandsAsync(this IHost host, string[] args);
}

namespace AdminKit;
public sealed class AdminKitOptions
{
    public AdminKitOptions UseNpgsql(string connectionString);   // runtime connection, required
    public string? MigrationsConnectionString { get; set; }      // migration role; default: runtime
    public bool ApplyMigrationsOnStart { get; set; }             // default false
    public string? MigrationsGrantTo { get; set; }               // startup grants, section 6
}

/// First wrapper component (ADR-0002, ADR-0010): page title + content. Uses MudBlazor inside;
/// no MudBlazor type in its parameters.
public partial class AdminPage : ComponentBase   // AdminPage.razor
{
    [Parameter, EditorRequired] public string Title { get; set; }
    [Parameter] public RenderFragment? Actions { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }
}
```

- `MapAdminKit` extends `IApplicationBuilder`, not `WebApplication`, so a host with a `Startup`
  class can use it too. The prefix rules: starts with `/`, has no trailing `/`, is not `/`, has
  no `{`, `}`, `*`, `?` or `#`. It is stored in an internal singleton (`AdminKitPath`).
- The extension methods use the framework namespaces, so the host needs no extra `using` (the
  common pattern of ASP.NET Core libraries; decision Q4).
- The placeholder `AdminKitVersion` (unshipped) is removed. The dashboard shows the version.

### Not public in #3

`AdminKitDbContext`, its entities, the unit of work implementation, the menu registry, the CLI
parser and all shell components except `AdminPage` stay `internal` (see risk R5 for `.razor`
files). `InternalsVisibleTo` goes to `AdminKit.Tests`, `AdminKit.IntegrationTests` and
`AdminKit.DesignHost`.

Page and permission attributes (`[AdminPermission]`, `[AdminAnyAdmin]`) are not in #3. They have
no effect without `IAdminAuthorization` (#5) and the page scan (#7). Until then the `AdminKit`
policy on every admin endpoint is the only check: any signed-in admin. #5 adds
`[AdminAnyAdmin]` to the dashboard.

## 4. `AddAdminKit`

It registers, in this order:

1. Options: `AddOptions<AdminKitOptions>().Configure(configure).ValidateOnStart()` and an
   internal `IValidateOptions<AdminKitOptions>` (section 7). A marker singleton makes a second
   call throw.
2. Data: an internal singleton `AdminKitDataSource` that owns an `NpgsqlDataSource` built from
   `UseNpgsql(...)`. It is not registered as `NpgsqlDataSource`, because a host often registers
   its own (the sample does). The internal context factory and the unit of work (section 6).
3. Auth: `AddAuthentication()` with no default scheme argument, then `AddCookie("AdminKit", ...)`.
   Cookie: name `__Secure-AdminKit`, `HttpOnly`, `SecurePolicy = Always`, `SameSite = Strict`,
   `LoginPath = "/login"` (relative to the branch path base, see section 5 step 5),
   `Cookie.Path` not set (the cookie handler then uses the request's original path base, which is
   `{host PathBase}{prefix}`). So the cookie options do not depend on the prefix, and work under a
   host `UsePathBase`. Lifetimes and the security stamp come in #4. Policy `AdminKit`:
   `AddAuthenticationSchemes("AdminKit").RequireAuthenticatedUser()`.
4. **Host default scheme is kept.** Since .NET 7, a host with exactly one scheme and no default
   (for example `AddAuthentication().AddJwtBearer()`) gets that scheme as the implicit default.
   A second scheme (`AdminKit`) removes the implicit default, and the host's API stops
   authenticating without an error. So AdminKit adds an internal
   `IPostConfigureOptions<AuthenticationOptions>`: when `DefaultScheme`,
   `DefaultAuthenticateScheme` and `DefaultChallengeScheme` are all null, and the registered
   schemes other than `AdminKit` are exactly one, it sets `DefaultScheme` to that scheme. This
   gives the host the same default it had before `AddAdminKit`. In every other case it changes
   nothing: a host with an explicit default keeps it; a host with no scheme or with two or more
   schemes and no default had no implicit default before either. When the app sets the switch
   `Microsoft.AspNetCore.Authentication.SuppressAutoDefaultScheme`, the post-configure does
   nothing, because the host had no implicit default. Spike S13 confirms the .NET 10 rule.
   Alternative rejected: fail the start. It forces every single-scheme host to change its code.
5. UI: `AddRazorComponents().AddInteractiveServerComponents()`, `AddMudServices()`,
   `AddLocalization()`. AdminKit does **not** call `AddCascadingAuthenticationState()` and does
   not register or replace `AuthenticationStateProvider` (section 5, "Admin authentication
   state").
6. `IAdminContext` (scoped), the internal scoped `AdminAuthenticationState` and an internal
   `CircuitHandler` (section 5).
7. The internal menu registry with one built-in entry: Dashboard.
8. A hosted service: start checks (section 7) and, if `ApplyMigrationsOnStart`, the migration
   (section 6).

Apart from step 4 (which only restores the host's own implicit default), it never sets
`DefaultScheme`, `DefaultAuthenticateScheme`, `DefaultChallengeScheme`, the default policy or the
fallback policy.

## 5. `MapAdminKit` and the branch

`app.Map(prefix, branch => ...)`. `Map` moves the prefix to `PathBase`, so every route in the
branch is relative to the prefix. The branch is terminal: a request under the prefix never
reaches host middleware after `MapAdminKit`.

### Host middleware that runs before the branch

`WebApplication` adds `UseRouting` at the start of the pipeline, and also adds
`UseAuthentication` and `UseAuthorization` after it when the host does not call them and the
auth services are registered. `AddAdminKit` registers the auth services, so every
`WebApplication` host gets this implicit authorization middleware **before** the branch. With a
host `FallbackPolicy = RequireAuthenticatedUser`, `/admin/x` then gets 401 (500 when there is no
default scheme) before the branch runs: no static assets, no redirect to the login page.

Design:

- **Guard endpoint.** `MapAdminKit` also adds one endpoint to the host's global route table
  (the `IEndpointRouteBuilder` of the `WebApplication`): `{prefix}/{**path}`, all methods,
  `.AllowAnonymous()`, display name `AdminKit branch guard`. Its route has a literal first
  segment, so it wins over a host `/{**slug}` catch-all and over `MapFallback*` (order
  `int.MaxValue`). It is mapped with the `RequestDelegate` overload and
  `.ExcludeFromDescription()`, so it is not in the host's OpenAPI document. The global (implicit or explicit) authorization middleware then sees an
  anonymous endpoint and passes the request on. The guard endpoint never runs: the branch is
  terminal, and step 1 of the branch clears it. A host route with a more specific literal
  (for example `/admin/health`) still wins; that is a host route conflict under the prefix, and
  the guide (#10) says not to map host routes under the prefix.
- **Explicit `UseAuthorization` before `MapAdminKit`.** `MapAdminKit` throws
  `InvalidOperationException` when `app.Properties` already contains `__AuthorizationMiddlewareSet`
  ("call app.MapAdminKit(...) before app.UseAuthorization()"). This is a deterministic check at
  start, not a run-time heuristic. The implicit middleware is added when the pipeline is built,
  after `MapAdminKit`, so it does not trigger the check; the guard endpoint covers it.
- A host `UseAuthentication()` before `MapAdminKit` is allowed: it only sets `HttpContext.User`
  from the host default scheme, and step 5 replaces it.
- Hosts with a `Startup` class (`IApplicationBuilder` that is not an `IEndpointRouteBuilder`) get
  no implicit middleware, so no guard endpoint is needed there.
- **Limit: host `UsePathBase` needs explicit auth calls.** `WebApplication` adds the implicit
  `UseAuthentication`/`UseAuthorization` before all host middleware, so before `UsePathBase` and
  before an explicit `UseRouting` after it. Then no endpoint is selected when the implicit
  authorization runs, the guard never matches, and a host fallback policy returns 401 for
  `/app/admin/*` (spike S12). A host that calls `UsePathBase` must call `UseAuthentication()` and
  `UseAuthorization()` itself, after `MapAdminKit`. The guide (#10) states this limit.
- **Admin endpoints and OpenAPI.** `UseEndpoints` in the branch adds the branch's endpoint data
  sources to the shared `RouteOptions.EndpointDataSources`. Routing stays separate (spike S1), but
  the global `EndpointDataSource` service, and so the host's OpenAPI document, lists the admin
  minimal-API endpoints. Every minimal-API endpoint that AdminKit maps in the branch gets
  `.ExcludeFromDescription()`. Razor component endpoints are not described.
- Spike S12 checks the implicit order, the guard precedence against a catch-all and a fallback,
  and that `/admin/...` works with a host fallback policy. Fallback if the guard fails: an
  `IStartupFilter` that maps the branch before all host middleware. Its cost: the host's
  forwarded headers and exception handler no longer run before the admin, so it needs a plan
  change and a re-review.

### Branch pipeline

| # | Step | Why |
|---|---|---|
| 1 | `context.SetEndpoint(null)`; `context.Request.RouteValues.Clear()` | `WebApplication` runs routing before the branch. A host fallback or catch-all can already be selected (T3) |
| 2 | Remove `__GlobalEndpointRouteBuilder` from `branch.Properties` before `UseRouting` | Without it, `UseRouting` in a branch of a `WebApplication` reuses the host's global endpoint route builder, and the admin endpoints are added to the host's route table (spike S1) |
| 3 | Hook for #4 (security headers, host and IP allowlist). Empty in #3 | |
| 4 | `UseRouting()` | Own route table |
| 5 | Admin authentication middleware: first sets `IAuthenticationFeature` with `OriginalPath = Request.Path` and `OriginalPathBase = Request.PathBase` (the branch values, `{host PathBase}{prefix}`); then `context.AuthenticateAsync("AdminKit")`; `context.User` = the principal, or an anonymous principal | Not `UseAuthentication()`: that uses the host's default scheme (for example JWT), and a JWT principal must never be `HttpContext.User` in the branch (T2). The feature is what `UseAuthentication` would set; without it the cookie handler builds the redirect from the outer path base and gives `/admin/admin/login`, and the cookie path is wrong under a host `UsePathBase` |
| 6 | Admin context middleware: fills `IAdminContext` from the request | |
| 7 | `UseAuthorization()` | Endpoint policy `AdminKit` |
| 8 | `UseAntiforgery()` | Required by Razor components; #4 uses it for the SSR forms |
| 9 | `UseEndpoints`: `MapStaticAssets()` with `.AllowAnonymous()`; `MapRazorComponents<AdminApp>().AddInteractiveServerRenderMode().RequireAuthorization("AdminKit")` | The hub is then at `{prefix}/_blazor`, static files at `{prefix}/_content/...` and `{prefix}/_framework/blazor.web.js` |

Details:

- **Static assets.** In .NET 10 `blazor.web.js` is a static web asset, so the branch needs
  `MapStaticAssets()`. Its endpoints have no authorization metadata, so a host fallback policy
  (for example "require a JWT user") would block the admin CSS and the script of the future login
  page. `.AllowAnonymous()` prevents this. These files are public package assets.
  `MapStaticAssets()` maps the whole manifest of the app, so host assets also answer under the
  prefix. They are public already; no new exposure (spike S3).
- **Base path.** `AdminApp` renders `<base href="{PathBase}/">` from `HttpContext.Request.PathBase`.
  All asset URLs are relative (`@Assets["_content/MudBlazor/MudBlazor.min.css"]`,
  `_framework/blazor.web.js`), and `<ImportMap />` resolves under the prefix. Blazor treats a link
  outside the base URI as external, so admin navigation never enters the host's router.
- **Render mode.** `AdminApp` renders `<AdminRoutes @rendermode="..."/>` with
  `InteractiveServer` unless `HttpContext.AcceptsInteractiveRouting()` is false. So #4 can add
  static SSR pages with `[ExcludeFromInteractiveRouting]` without a change to the shell.
- **Hub authorization.** `RequireAuthorization("AdminKit")` on the Razor components builder must
  also cover the hub and its negotiate endpoint (spike S4). If it does not, the branch adds the
  policy to the hub endpoints by a convention on endpoint metadata.
- **Two Blazor apps.** A host with its own `MapRazorComponents<HostApp>()` has a second hub at
  `/_blazor`. The admin router knows only the AdminKit assembly. Spike S2 checks that both work in
  one process, also with a host that uses Identity and its revalidating provider.
- **Redirect and cookie path.** With step 5, the unauthenticated redirect goes to
  `{host PathBase}{prefix}/login?ReturnUrl=...` (for example `/admin/login`, or `/app/admin/login`
  under `UsePathBase("/app")`), never `/admin/admin/login`. A cookie that #4 issues gets
  `Path={host PathBase}{prefix}`.
- **Admin authentication state.** `AuthenticationStateProvider` is one scoped service for the
  whole process. A host Blazor app with Identity registers
  `IdentityRevalidatingAuthenticationStateProvider`, which revalidates every circuit against the
  host's user store. If the admin read its user from that provider, the host provider would sign
  admins out of their circuits. So the admin never uses it:
  - An internal scoped `AdminAuthenticationState` holds the admin principal. In a request (SSR,
    prerender, endpoints) it comes from `HttpContext.User` that step 5 set. In a circuit the
    `CircuitHandler` sets it once at circuit start from the hub connection's `HttpContext.User`
    (the hub endpoint was authorized with the `AdminKit` policy, so this is the admin principal;
    spike S7).
  - `AdminRoutes` (the interactive root, not the static `AdminApp`: a cascading value does not
    cross a render-mode boundary, spike S2) wraps the admin tree in its own `CascadingValue` of
    `Task<AuthenticationState>` from `AdminAuthenticationState`. The nearest cascading value wins, so `AuthorizeView` and
    `[CascadingParameter] Task<AuthenticationState>` in admin components get the admin state, also
    when the host calls `AddCascadingAuthenticationState()`.
  - `IAdminContext` reads `AdminAuthenticationState`, never `AuthenticationStateProvider`.
  - #4 revalidates the security stamp with its own timer in the AdminKit `CircuitHandler`, not
    with `RevalidatingServerAuthenticationStateProvider`.
  - The host provider can still be created in an admin circuit (the hub sets the initial state
    through `IHostEnvironmentAuthenticationStateProvider`). Its revalidation then finds no host
    user and changes only its own state, which the admin does not read. Cost: one host user-store
    query per revalidation interval per admin circuit. Documented in #10.
- **`IAdminContext`.** Scoped. Actor from `AdminAuthenticationState`
  (`ClaimTypes.NameIdentifier`, `ClaimTypes.Name`; #4 defines the claims), else
  `AdminActor.Anonymous`; IP from `Connection.RemoteIpAddress` (in a circuit: captured at circuit
  start, spike S7); correlation ID from `Activity.Current?.TraceId` or `TraceIdentifier`. It never
  reads `IHttpContextAccessor` after circuit start. The CLI uses `AdminActor.System("cli")`. A new
  correlation ID per action comes with the action runner (#7) through an internal setter.

## 6. Database

### Context and model

- `internal sealed class AdminKitDbContext : DbContext`, `HasDefaultSchema("admin")`.
- Names are `snake_case`. The `EFCore.NamingConventions` package is not allowed (ADR-0008), so an
  internal model convention sets snake_case table, column, key, index and foreign key names. A
  unit test checks every name in the model.
- History table: `MigrationsHistoryTable("__migrations_history", "admin")`.
- First migration `InitialCreate`: `EnsureSchema("admin")` and table `settings`
  (`key text PK`, `value jsonb NOT NULL`, `updated_at timestamptz NOT NULL`,
  `updated_by text NOT NULL`). `settings` is in the data model already; it gives the migration
  real content and proves `jsonb` and `timestamptz` mapping. `updated_by` is `text`, because a
  system actor (`system:cli`) is not a `uuid` (decision Q2).
- No migration is shipped before 0.1.0, so the migrations of #3 to #6 are squashed into one
  `InitialCreate` before the 0.1.0 tag (#11). After 0.1.0 a shipped migration never changes
  (decision Q2).
- No retry strategy (`EnableRetryOnFailure` is off). A retrying strategy conflicts with the
  user transactions of the unit of work.

### Connection and unit of work

A Blazor circuit is one DI scope for hours. A context or an open connection per scope would hold
a pooled connection for the whole circuit. So nothing holds a connection between operations:

- Internal `AdminDbContextFactory.CreateAsync()`: in an active unit of work it returns a context on
  the unit's connection and calls `Database.UseTransaction(tx)`; otherwise a context on the data
  source (a pooled connection that opens and closes per operation). The caller disposes it.
- `IAdminUnitOfWork.ExecuteAsync(work)`: opens a connection from the data source, begins a
  transaction, stores the unit in an `AsyncLocal` (safe with interleaved async work in one
  circuit), runs `work`, commits; on an exception it rolls back and rethrows. A nested call joins
  the outer unit. The connection closes at the end.
- Module packages with their own contexts (v0.2) use the same factory. That public registration
  API comes with its first user, not in #3.
- Check in spike S6: per-unit `DbContextOptions` with a different connection must not create a
  new EF internal service provider each time (`ManyServiceProvidersCreatedWarning`).

### Applying migrations

| Way | How |
|---|---|
| Startup option | `o.ApplyMigrationsOnStart = true`. An `IHostedLifecycleService` migrates in `StartingAsync`, before the server accepts requests (spike S8). A failure stops the start |
| CLI | `if (await app.RunAdminKitCommandsAsync(args)) return;` in `Program.cs`, then `dotnet MyApi.dll admin-kit migrate [--grant-to <role>]` |

- Both use `MigrationsConnectionString` when it is set, else the runtime connection string.
- Concurrent starts of several instances: EF Core 9+ takes a database lock during `Migrate`.
  Spike S6 checks the Npgsql provider; if it has no lock, AdminKit takes
  `pg_advisory_lock(<constant key>)` around the migration.

### Grants to the runtime role

One internal `GrantRuntimeRights(role)` step, used by the CLI and by the startup path. It runs
after the migration, in its own transaction, on the migration connection:

1. **Validate the role name** (in C#, before any SQL): reject `public` (any case; in a GRANT,
   `public` means `PUBLIC`, so every role would get the rights) and every name that starts with
   `pg_` (reserved system roles). Reject an empty name. Error, exit code 2.
2. **Check that the role exists** with a parameterized query:
   `SELECT 1 FROM pg_roles WHERE rolname = @role`. No row: error "role does not exist", exit
   code 1. The check also stops a name that only differs in case from a real role.
3. **Grant.** GRANT cannot take a bind parameter. The SQL text is constant: the name goes in as a
   parameter with `set_config('adminkit.grant_to', @role, true)`, and a `DO` block builds each
   statement with `format('... TO %I', current_setting('adminkit.grant_to'))`. `%I` is
   `quote_ident`: it doubles embedded quotes and quotes every name that is not a plain lowercase
   identifier, so the name is always one identifier. The `DO` block also rejects `public` again
   (defense in depth). Statements: `GRANT USAGE ON SCHEMA admin`, `GRANT SELECT, INSERT, UPDATE,
   DELETE ON ALL TABLES IN SCHEMA admin`, `GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA admin`.
   #6 narrows `audit_entries` to `SELECT, INSERT, DELETE`. No string-built SQL in C#, so no
   CA2100. The transaction starts with `pg_advisory_xact_lock(<constant key>)`, because concurrent
   `GRANT` statements on one object fail with "tuple concurrently updated" (PR 1 review). After
   the grants, `REVOKE ALL ON admin.__migrations_history` keeps the runtime role off the history
   table. Because of that revoke, a grant to the migration role itself (`current_user`) or to the
   owner of schema `admin` or of the history table is rejected before the migration (exit code 2;
   options error for `MigrationsGrantTo` equal to the user of `MigrationsConnectionString`), PR 1
   review round 2.

| Path | Grants |
|---|---|
| CLI `admin-kit migrate --grant-to <role>` | Yes, to `<role>` |
| CLI `admin-kit migrate` without `--grant-to` | None. One-role setup, or the operator grants by other means |
| Startup, `MigrationsConnectionString` not set (one role) | None needed: the runtime role owns the tables |
| Startup, `MigrationsConnectionString` set, `o.MigrationsGrantTo = "<role>"` | Yes, to `<role>`, after every startup migration, so new tables of an upgrade get the rights |
| Startup, `MigrationsConnectionString` set, `MigrationsGrantTo` not set | None. AdminKit logs a warning at start: the runtime role may lack rights on new tables after an upgrade |

New option: `public string? MigrationsGrantTo { get; set; }` on `AdminKitOptions`. Validation:
the same name rules as step 1; it is allowed only with `MigrationsConnectionString` (with one
role, a grant to another role is not needed); it is used only by the startup path (the CLI
uses `--grant-to`).
- CLI behavior: `args[0] != "admin-kit"` returns false. Unknown command or bad arguments: usage on
  stderr, exit code 2. Failure: message on stderr, exit code 1. Success: exit code 0. Options are
  validated before the command runs (hosted services do not start, so `ValidateOnStart` does not
  run). The CLI parser is internal and has one command in #3; #4 adds `create-superadmin`,
  `setup-token` and `unlock` to it.

## 7. Validation on start

| Check | When | Result |
|---|---|---|
| `UseNpgsql` not called, or the connection string does not parse (`NpgsqlConnectionStringBuilder`) | start (`ValidateOnStart`), CLI | `OptionsValidationException` with the option name and a fix |
| `MigrationsConnectionString` set but does not parse | start, CLI | same |
| `AddAdminKit` called twice | at the call | `InvalidOperationException` |
| `MapAdminKit` without `AddAdminKit` | at the call | `InvalidOperationException` ("call services.AddAdminKit(...)") |
| `MapAdminKit` called twice, or prefix not valid | at the call | `InvalidOperationException` / `ArgumentException` |
| `AddAdminKit` without `MapAdminKit` | start (hosted service) | `InvalidOperationException` ("call app.MapAdminKit(...)") |
| `MapAdminKit` after an explicit `UseAuthorization()` (`app.Properties` has `__AuthorizationMiddlewareSet`) | at the call | `InvalidOperationException` ("call app.MapAdminKit(...) before app.UseAuthorization()") |
| `MigrationsGrantTo` is `public`, starts with `pg_`, or is set without `MigrationsConnectionString` | start, CLI | `OptionsValidationException` |
| `ApplyMigrationsOnStart` with `MigrationsConnectionString` and no `MigrationsGrantTo` | start | warning in the log, start continues |

No database check on start: a host can start before its database is reachable. A missing
migration shows as a clear Npgsql error on the first admin query.

## 8. Shell and resources

Components (internal where the Razor compiler allows it; risk R5):

- `AdminApp`: the root. `<html>`, `<head>` with base, MudBlazor CSS, `adminkit.css`,
  `<ImportMap />`, `<HeadOutlet />`; `<body>` with `AdminRoutes` and `blazor.web.js`.
- `AdminRoutes`: `<Router AppAssembly="typeof(AdminApp).Assembly">` with `RouteView`,
  `DefaultLayout = AdminLayout` and a not-found page (.NET 10 `NotFoundPage`). #5 changes it to
  `AuthorizeRouteView`; #7 adds `AdditionalAssemblies` from modules.
- `AdminLayout`: `MudThemeProvider`, `MudLayout`, app bar with the product name, drawer with
  `AdminNavMenu`, main content in an `ErrorBoundary`, reconnect UI with resource strings.
- `AdminNavMenu`: renders the internal menu registry, grouped and ordered. In #3 the registry has
  one entry: Dashboard (`""`, the prefix root). #7 adds module items; #5 hides items by
  permission.
- `Dashboard` (`@page "/"`): an `AdminPage` with the title "Dashboard", an empty state ("No
  widgets yet"; #7 adds widgets) and the package version.
- `NotFound`: 404 inside the shell.

Every `.razor` file starts with its own `@using` lines; no `_Imports.razor` (ADR-0010).

Resources from day one:

- `Resources/AdminKitStrings.resx` (neutral = English) with an internal marker class
  `AdminKitStrings`; components inject `IStringLocalizer<AdminKitStrings>`. No literal UI text in
  markup; a unit test scans the `.razor` files for text nodes outside `@L[...]` (simple regex;
  allowlist for symbols).
- `[assembly: ResourceLocation("Resources")]` and `[assembly: RootNamespace("AdminKit")]`. The
  host's `LocalizationOptions.ResourcesPath` is global; without these attributes a host value such
  as `"Translations"` would break the AdminKit lookup (spike S9).
- The host's request culture can be any culture. Without translations the neutral resources
  answer, so the UI stays English.

## 9. Tests

Tests first for each part. The ADR-0010 check is a required test.

### Unit and bUnit (`tests/AdminKit.Tests`)

- Options validator: every row of section 7 that does not need a host.
- Prefix rules: valid and not valid values.
- CLI parser: `migrate`, `migrate --grant-to r`, missing role value, unknown command, other args
  return "not a command".
- Model: every table is in schema `admin`; every table, column and index name is snake_case; the
  history table name.
- Unit of work with a fake: nested call joins; exception rolls back and rethrows (the real
  transaction is an integration test).
- `AdminActor.System("cli")` gives `system:cli`; `Anonymous` kind.
- Resources: every key has a non-empty value; no literal text in `.razor` files.
- bUnit (`AddMudServices`, loose JS interop, `AddLocalization`):
  - `AdminPage` renders the MudBlazor element (for example class `mud-typography`), not a plain
    tag (ADR-0010 check), and renders `Title`, `Actions`, `ChildContent`.
  - `AdminNavMenu` renders the registry entries in order and group, with the correct `href`.
  - `Dashboard` renders the resource strings and the version.

### Integration (`tests/AdminKit.IntegrationTests`)

`tests/AdminKit.TestHost` is one host; the setting `Scenario` selects its pipeline. A shared
PostgreSQL container per test class; a new database per test where the test migrates.

| Scenario | Host pipeline |
|---|---|
| `plain` | `AddAdminKit`, `MapAdminKit("/admin")` |
| `fallback` | plus `MapGet("/{**slug}")` catch-all and `MapFallbackToFile("index.html")` |
| `jwt` | JWT bearer as the explicit default scheme (symmetric test key made in the test), `FallbackPolicy = RequireAuthenticatedUser`, explicit `UseAuthentication`/`UseAuthorization` after `MapAdminKit`, `GET /api/me` |
| `jwt-single` | `AddAuthentication().AddJwtBearer()` with **no** default scheme (the .NET 7+ implicit default), `GET /api/me` with `RequireAuthorization()` |
| `jwt-implicit` | like `jwt`, but the host never calls `UseAuthentication`/`UseAuthorization` (`WebApplication` adds them before the branch), `FallbackPolicy = RequireAuthenticatedUser`, plus a `/{**slug}` catch-all |
| `pathbase` | JWT bearer as the default scheme, `FallbackPolicy = RequireAuthenticatedUser`; `UsePathBase("/app")`, `UseRouting()`, `MapAdminKit("/admin")`, then explicit `UseAuthentication()` and `UseAuthorization()` (the limit in section 5) |
| `auth-before` | explicit `UseAuthorization()` before `MapAdminKit` (start must fail) |
| `blazor` | the host's own `MapRazorComponents<HostApp>().AddInteractiveServerRenderMode()` and `MapStaticAssets()` at the root |
| `blazor-identity` | `blazor` plus ASP.NET Core Identity for host users, `AddCascadingAuthenticationState()` and `IdentityRevalidatingAuthenticationStateProvider` (revalidation interval shortened in the test) |
| `localized` | `AddLocalization(o => o.ResourcesPath = "Translations")`, request culture `uk` |

A test admin cookie: an internal test helper protects an `AuthenticationTicket` with the
`AdminKit` cookie options' `TicketDataFormat` from the host's DI. #4 replaces it with a real
sign-in in its own tests.

Cases:

- **Migrations.** On an empty database: `admin.__migrations_history` and `admin.settings` exist;
  `public."__EFMigrationsHistory"` does not exist. A second run changes nothing.
  `HasPendingModelChanges()` is false. A host context with the default history table migrates in
  the same database without a clash.
- **CLI.** In process: `["admin-kit","migrate"]` returns true, exit code 0, database migrated;
  `["--urls","x"]` returns false; `["admin-kit","nope"]` exit code 2 with usage; `--grant-to`
  with an existing role: the role can `SELECT` and `INSERT` on `admin.settings` and cannot
  `DROP TABLE`; a role name with quotes and a semicolon is used as one quoted identifier (the
  command fails because the role does not exist, and no other statement runs); `--grant-to public`
  and `--grant-to PUBLIC` are rejected with exit code 2 and no grant is made (check
  `has_table_privilege('public', ...)` stays false); `--grant-to pg_read_all_data` is rejected; a
  role that does not exist fails with exit code 1; a role with a mixed-case quoted name
  (`"Runtime Role"`) gets the rights; uses `MigrationsConnectionString` when set. One out-of-process test runs
  `dotnet AdminKit.TestHost.dll admin-kit migrate` and checks the exit code.
- **Startup option.** `ApplyMigrationsOnStart = true`: the first request after start finds the
  tables. Two hosts start at the same time on one empty database: both start, one migration.
  With `MigrationsConnectionString` (migration role) and `MigrationsGrantTo` (runtime role): the
  runtime role can read and write `admin.settings` after start. Without `MigrationsGrantTo`: the
  warning is logged.
- **Start validation.** No `UseNpgsql`; bad connection string; `AddAdminKit` without
  `MapAdminKit`; `MapAdminKit` twice; bad prefix; `auth-before` scenario; `MigrationsGrantTo`
  rules. Each fails with the expected exception type and
  message.
- **Fallback host (T3).** `GET /admin/` without cookie: 302 to `/admin/login`, not the host
  `index.html`. With cookie: 200, shell HTML with `<base href="/admin/">` and the Dashboard link.
  `GET /admin/nope` with cookie: the admin 404 page, not the host fallback.
  `GET /admin/_framework/blazor.web.js` and the MudBlazor CSS under `/admin/_content/`: 200 without
  cookie. `GET /other`: the host catch-all still answers.
- **JWT host (T2).** After `AddAdminKit` the default authenticate scheme is still the bearer
  scheme. A valid JWT on `/admin/`: 302 to login (no admin access). A valid JWT on
  `POST /admin/_blazor/negotiate`: denied. The admin cookie on `/api/me`: 401. A JWT on `/api/me`:
  200. Admin static assets: 200 without any credential, despite the host fallback policy.
- **JWT-only host, no default scheme (`jwt-single`).** After `AddAdminKit`, a valid JWT on
  `/api/me` gives 200 and no JWT gives 401 (the host API still authenticates); the default
  authenticate scheme is the bearer scheme; `/admin/` without cookie redirects to the login page.
- **Implicit middleware (`jwt-implicit`).** `/admin/` without credentials: 302 to `/admin/login`
  (not 401 or 500); `/admin/_framework/blazor.web.js`: 200; with the admin cookie: shell 200;
  `/api/me` with JWT: 200, without: 401; `/other`: 401 from the host fallback policy (the guard
  endpoint does not open host routes).
- **Path base (`pathbase`).** `/app/admin/` without cookie: 302 to `/app/admin/login?ReturnUrl=...`,
  never `/admin/admin/login` or `/app/admin/admin/login`; in the `plain` scenario the redirect is
  `/admin/login`. A test-only sign-in endpoint in the branch issues the cookie: `Path=/app/admin`
  (and `Path=/admin` in `plain`), `HttpOnly`, `Secure`, `SameSite=Strict`. The
  admin cookie on negotiate: 200, and a SignalR handshake on `/admin/_blazor` succeeds
  (TestServer WebSocket client).
- **Blazor host.** `/` renders the host app; `/admin/` (with cookie) renders the admin shell;
  `/_blazor/negotiate` (host hub) works without a cookie; `/admin/_blazor/negotiate` without
  cookie is denied.
- **Host Identity provider (`blazor-identity`).** With the admin cookie, the shell renders the
  admin actor (SSR). A bUnit test renders `AdminApp` content with a host
  `AuthenticationStateProvider` that returns anonymous, and the admin tree still gets the admin
  state from `AdminAuthenticationState`. The circuit case (host revalidation does not change the
  admin state) is spike S2; #4 adds an automated circuit test with the real sign-in.
- **Localized host.** The shell shows the English strings, not resource keys.
- **Admin context.** An admin endpoint test probe (test host only, mapped in the branch through
  an internal test hook on the options; `InternalsVisibleTo`) returns `IAdminContext` values:
  actor from the cookie, IP, correlation ID; anonymous without cookie.
- **Unit of work.** Two contexts in one unit share the transaction: a thrown exception after two
  writes leaves no row; a commit keeps both.

The existing sample tests stay. The sample changes only to call `AddAdminKit` and `MapAdminKit`
and `RunAdminKitCommandsAsync`; #10 owns the rest.

## 10. Risks and spike

A spike (throwaway branch, about one day) checks these points before the first code PR. The
results go into this file as a "Spike results" section. A failed point changes this plan before
code starts.

| ID | Point to confirm on .NET 10 | Fallback if it fails |
|---|---|---|
| S1 | `UseRouting` in an `app.Map` branch of a `WebApplication` uses the global endpoint route builder; removing `__GlobalEndpointRouteBuilder` from the branch properties gives an own route table | Own `EndpointDataSource` + matcher is not available publicly; then use `MapGroup(prefix)` on the global route table plus a branch for middleware only. Plan change, re-review |
| S2 | Two `MapRazorComponents` roots with `AddInteractiveServerRenderMode` in one app (host `/_blazor`, admin `/admin/_blazor`) both render and connect; with a host that uses Identity and `IdentityRevalidatingAuthenticationStateProvider`, an admin circuit keeps its admin state after the host provider revalidates (short interval in the spike) | Document "one Blazor app per host" as a limit; ask the maintainer |
| S3 | `MapStaticAssets()` in the branch serves `_framework/blazor.web.js`, `_content/MudBlazor/*` and fingerprinted URLs under the prefix; `@Assets[...]` and `<ImportMap />` resolve under `PathBase`; the manifest is found under `WebApplicationFactory` | `UseStaticFiles` with the static web assets file provider in the branch |
| S4 | `RequireAuthorization` on `MapRazorComponents` applies to the hub and negotiate endpoints | Convention that adds the policy to endpoints whose metadata is the hub |
| S5 | The Razor compiler cannot make a `.razor` component `internal` (generated `public partial class`) | See R5 |
| S6 | EF Core 10 + Npgsql: migration lock; the history table schema is created; the design-time factory in the startup project is found; per-unit connections do not create new internal service providers | Advisory lock; explicit `EnsureSchema`; factory in `AdminKit` (internal) |
| S7 | A `CircuitHandler` can read the hub connection's `HttpContext.User` (the admin principal) and the remote IP at circuit start | Capture the IP in the prerender pass and pass it as persisted component state |
| S8 | `IHostedLifecycleService.StartingAsync` runs before the server accepts requests | Run the migration in `MapAdminKit`'s startup path (`IStartupFilter`) |
| S9 | `ResourceLocation` + `RootNamespace` assembly attributes override the host's `ResourcesPath` | Own `IStringLocalizerFactory` for AdminKit types only |
| S12 | `WebApplication` adds `UseAuthentication`/`UseAuthorization` after the global routing and before `MapAdminKit` when the host does not call them; the guard endpoint `{prefix}/{**path}` with `AllowAnonymous` wins over a host catch-all and a fallback, and `/admin/...` (static assets, redirect) works with a host `FallbackPolicy = RequireAuthenticatedUser`, with and without a default scheme; `UseAuthorization()` sets `__AuthorizationMiddlewareSet` in `app.Properties` | `IStartupFilter` that maps the branch before all host middleware (loses host forwarded headers before the admin); plan change and re-review |
| S13 | A host with `AddAuthentication().AddJwtBearer()` (no default) loses its implicit default when `AdminKit` is added, and the post-configure restores it; the `SuppressAutoDefaultScheme` switch name and behavior on .NET 10 | Start failure with a clear message ("set a default scheme in AddAuthentication(...)") |
| S14 | Step 5 with `IAuthenticationFeature` gives the redirect `/admin/login` and `/app/admin/login` under `UsePathBase("/app")`, and a cookie with `Path=/app/admin` | Build `LoginPath` from `Request.PathBase` in the cookie events (`OnRedirectToLogin`) |

Other risks:

- **R5: public shell components.** If S5 confirms that `.razor` components are always public,
  the layout, nav menu, dashboard and root become public types and `PublicAPI` lines. ADR-0009
  says page layout is not public API. Options: (a) keep them `.razor`, in namespace
  `AdminKit.Shell` with `[EditorBrowsable(Never)]` and a CHANGELOG note that they are not a
  contract; (b) write them as internal C# `ComponentBase` classes. Decision Q3: (a), consistent
  with ADR-0010.
- **Host circuit options are global.** `CircuitOptions` and `HubOptions` of the host apply to
  admin circuits too (for example `DetailedErrors`). Documented in #10; no fix in #3.
- **Sticky sessions.** More than one instance needs sticky sessions for `{prefix}/_blazor` and
  shared Data Protection keys. Documented in #10.
- **MudBlazor version.** `AddMudServices` uses `TryAdd`; a host with another MudBlazor major
  fails at build (NuGet). ADR-0002 accepts this.
- **Pre-release migrations.** Until 0.1.0 is tagged no migration is shipped; they are squashed
  before the tag (decision Q2).

## 11. PR split

Too large for one reviewable PR. Three code PRs after the spike; the last one closes #3:

1. **Spike** (no PR to `main`): S1 to S14. Results go into this file in a follow-up commit of
   this plan PR, as a "Spike results" section.
2. **PR 1: options, database and CLI.** `AdminKit.Abstractions` (`IAdminContext`, `AdminActor`,
   `AdminActorKind`, `IAdminUnitOfWork`), `AddAdminKit` (options with `MigrationsGrantTo`, data
   source, validation, hosted service), `AdminKitDbContext`, snake_case convention,
   `InitialCreate`, unit of work, `RunAdminKitCommandsAsync` + `migrate --grant-to` with the role
   checks, `ApplyMigrationsOnStart` with startup grants, `tools/AdminKit.DesignHost`,
   `.config/dotnet-tools.json`, `tests/AdminKit.TestHost` (scenario `plain`), unit tests and the
   migration, CLI, grant, startup and validation integration tests. `MapAdminKit` is not in this
   PR, so the "AddAdminKit without MapAdminKit" check comes in PR 2.
3. **PR 2: pipeline and auth.** `MapAdminKit`, the guard endpoint, the `__AuthorizationMiddlewareSet`
   check, the branch steps, the `IAuthenticationFeature` step, the cookie scheme and policy, the
   default-scheme post-configure, `AdminAuthenticationState`, the `IAdminContext` implementation and
   circuit handler. A minimal internal root component (no MudBlazor) so the branch has a page to
   serve. Scenarios `fallback`, `jwt`, `jwt-single`, `jwt-implicit`, `pathbase`, `auth-before`,
   `blazor`, `blazor-identity` and their tests.
4. **PR 3: shell and resources.** MudBlazor, `AdminApp`/`AdminRoutes`/`AdminLayout`/`AdminNavMenu`,
   dashboard, not-found page, `AdminPage` (ADR-0010 check), resources and the `localized`
   scenario, removal of `AdminKitVersion`, sample update, bUnit tests.

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry, `PublicAPI.Unshipped.txt`
lines, `docs/architecture.md` updated where this plan adds a detail (the `settings.updated_by`
type, `AdminActorKind`, `MigrationsGrantTo`, the guard endpoint and the `MapAdminKit` order rule,
the default-scheme rule, the `__GlobalEndpointRouteBuilder` step, `AllowAnonymous` on static
assets, the admin authentication state, the CLI exit codes and role checks).

## 12. Decisions (maintainer answers in the plan review)

| # | Question | Decision |
|---|---|---|
| Q1 | Cookie scheme and `AdminKit` policy in #3, sign-in in #4 | Yes. `{prefix}/login` returns 404 until #4 |
| Q2 | First migration and pre-release migrations | Table `settings` with `updated_by text`. Squash the unreleased migrations into one `InitialCreate` before 0.1.0 |
| Q3 | `.razor` components that cannot be internal (S5) | (a): public types in `AdminKit.Shell`, `[EditorBrowsable(Never)]`, documented as not a contract; consistent with ADR-0010 |
| Q4 | Namespace of the extension methods | Framework namespaces |
| Q5 | `UseNpgsql(NpgsqlDataSource)` | Not now. Only `UseNpgsql(string)`; the overload comes when a user asks for it |
| Q6 | `IAdminContext` in #3 | Keep it in #3: the circuit capture belongs with the pipeline work |

No open questions at the moment.

## 13. Spike results

Spike on .NET SDK 10.0.403, EF Core 10.0.15, Npgsql EF Core provider 10.0.4, MudBlazor 9.14.0,
PostgreSQL 18, headless Chromium for the circuit checks. Throwaway projects outside the repo.
No result breaks the design. Changes to the plan text are marked "changed".

| ID | Result |
|---|---|
| S1 | Pass. On .NET 10 the branch has no `__GlobalEndpointRouteBuilder` at `MapAdminKit` time; `UseRouting` in the branch makes its own route table (admin routes give 404 at the root, host routes do not change). Step 2 stays as a guard. Changed: the branch endpoint data sources are added to the shared `RouteOptions.EndpointDataSources`, so the host's OpenAPI document listed the admin minimal-API endpoints; every such endpoint gets `.ExcludeFromDescription()` (section 5) |
| S2 | Pass. Host app at `/` and admin at `/admin/` are both interactive in one process (hubs `/_blazor` and `/admin/_blazor`). With a host revalidating provider (2 s, returns "not valid"), the host provider became anonymous and the admin circuit kept the admin principal. Changed: the `CascadingValue` goes in `AdminRoutes`, the interactive root (section 5) |
| S3 | Pass. `MapStaticAssets()` in the branch serves `_framework/blazor.web.js`, `_content/MudBlazor/*` and the fingerprinted URLs under `/admin/`; `@Assets[...]` and `<ImportMap />` resolve under the path base; also under `WebApplicationFactory`. Host assets also answer under the prefix (expected, public) |
| S4 | Pass. `RequireAuthorization("AdminKit")` on `MapRazorComponents` covers the hub: `POST /admin/_blazor/negotiate` gives 401 without the cookie and with a valid JWT, 200 with the cookie |
| S5 | Confirmed. A `.razor` component is a public class; an `internal partial` declaration gives CS0262. R5 and Q3 (a) stand |
| S6 | Pass. Npgsql takes `LOCK TABLE admin.__migrations_history IN ACCESS EXCLUSIVE MODE` in the migration transaction and creates schema `admin` before the history table; three runs of two concurrent migrations on an empty database: both succeed, one history row. No advisory lock needed. An internal `IDesignTimeDbContextFactory` in the startup project is found. 40 units with per-unit connection contexts and data-source contexts: no `ManyServiceProvidersCreatedWarning` (set to throw). An internal migration class is applied. Changed: generated migrations are made `internal` (section 2) |
| S7 | Pass. In `CircuitHandler.OnCircuitOpenedAsync`, `IHttpContextAccessor.HttpContext` is the hub request: `User` is the admin principal and the remote IP is set. It runs before the first interactive render |
| S8 | Pass. `IHostedLifecycleService.StartingAsync` (3 s delay) ended before Kestrel listened |
| S9 | Pass. With `ResourceLocation("Resources")` and `RootNamespace`, a host `ResourcesPath = "Translations"` and culture `uk` still give the neutral string |
| S12 | Pass without a path base: implicit middleware, fallback policy, catch-all and `MapFallbackToFile`: `/admin/` 302 to login, assets 200, `/other` 401 (JWT host) or the catch-all (open host); `UseAuthorization()` before the map makes `MapAdminKit` throw. The guard is not in the OpenAPI document. With `UsePathBase` and only the implicit middleware: 401 (the limit in section 5, from the plan review) |
| S13 | Pass. `AddAuthentication().AddJwtBearer()` plus `AdminKit`: without the post-configure the default scheme is null and `/api/me` gives 500; with it, `Bearer` is the default again. The switch name `Microsoft.AspNetCore.Authentication.SuppressAutoDefaultScheme` is right: with it set, the host has no default before and after AdminKit. Note: a host with no scheme of its own gets `AdminKit` as the implicit default (one scheme); only a host endpoint that requires authorization without a scheme sees it (a challenge to the admin login instead of an exception). PR 2 documents it |
| S14 | Pass. Redirect `/admin/login?ReturnUrl=%2Fadmin%2F`, cookie `path=/admin`; under `UsePathBase("/app")` with explicit auth calls: `/app/admin/login`, `path=/app/admin`. Flags: `secure`, `samesite=strict`, `httponly` |

Grant check (section 6) on the same database: `public`, `PUBLIC` and `pg_read_all_data` stopped by
the `DO` block; a name with a quote and a semicolon stayed one identifier ("role does not
exist"); `"Runtime Role"` got the rights; the runtime role could `SELECT` and `INSERT` but not
`DROP TABLE` ("must be owner").

## Revision log

- Round 2 (plan review CHANGES): kept the host's implicit default scheme (section 4 step 4,
  S13, `jwt-single`); guard endpoint for the implicit authorization middleware and a
  deterministic `MapAdminKit` order check (section 5, S12, `jwt-implicit`, `auth-before`);
  `IAuthenticationFeature` in the branch, `LoginPath = "/login"`, no `Cookie.Path` (S14,
  `pathbase`; R10, S10 and S11 removed); own admin authentication state, independent of the host
  `AuthenticationStateProvider` (`blazor-identity`, S2); role checks for grants and
  `MigrationsGrantTo` for the startup path (section 6); PR 2 split in two; decisions Q1 to Q6.
- Spike and plan review round 2 notes: spike results (section 13); guard endpoint excluded from
  OpenAPI, and the same for the branch's minimal-API endpoints; the `UsePathBase` limit and the
  host shape of the `pathbase` scenario; the admin `CascadingValue` in `AdminRoutes`; generated
  migrations made `internal`.
