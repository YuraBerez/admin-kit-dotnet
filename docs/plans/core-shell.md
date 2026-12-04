# Implementation plan: core shell (#3)

- Issue: #3 (Core: `AddAdminKit` / `MapAdminKit`, shell and admin database)
- Status: DRAFT, for plan review. No production code before the plan is approved.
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
  common pattern of ASP.NET Core libraries). Open question Q4.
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
   Cookie: name `__Secure-AdminKit`, `Path` = prefix, `HttpOnly`, `SecurePolicy = Always`,
   `SameSite = Strict`, `LoginPath` = `{prefix}/login`. The prefix is known only after
   `MapAdminKit`, so an internal `IConfigureNamedOptions<CookieAuthenticationOptions>` reads
   `AdminKitPath` when the options are first built (risk R10). Lifetimes and the security stamp
   come in #4. Policy `AdminKit`: `AddAuthenticationSchemes("AdminKit").RequireAuthenticatedUser()`.
4. UI: `AddRazorComponents().AddInteractiveServerComponents()`, `AddMudServices()`,
   `AddLocalization()`, `AddCascadingAuthenticationState()`.
5. `IAdminContext` (scoped) and an internal `CircuitHandler` (section 5).
6. The internal menu registry with one built-in entry: Dashboard.
7. A hosted service: start checks (section 7) and, if `ApplyMigrationsOnStart`, the migration
   (section 6).

It never sets `DefaultScheme`, `DefaultAuthenticateScheme`, `DefaultChallengeScheme`, the
default policy or the fallback policy.

## 5. `MapAdminKit` and the branch

`app.Map(prefix, branch => ...)`. `Map` moves the prefix to `PathBase`, so every route in the
branch is relative to the prefix. The branch is terminal: a request under the prefix never
reaches host middleware after `MapAdminKit`.

Branch pipeline:

| # | Step | Why |
|---|---|---|
| 1 | `context.SetEndpoint(null)`; `context.Request.RouteValues.Clear()` | `WebApplication` runs routing before the branch. A host fallback or catch-all can already be selected (T3) |
| 2 | Remove `__GlobalEndpointRouteBuilder` from `branch.Properties` before `UseRouting` | Without it, `UseRouting` in a branch of a `WebApplication` reuses the host's global endpoint route builder, and the admin endpoints are added to the host's route table (spike S1) |
| 3 | Hook for #4 (security headers, host and IP allowlist). Empty in #3 | |
| 4 | `UseRouting()` | Own route table |
| 5 | Admin authentication middleware: `context.AuthenticateAsync("AdminKit")`; `context.User` = the principal, or an anonymous principal | Not `UseAuthentication()`: that uses the host's default scheme (for example JWT), and a JWT principal must never be `HttpContext.User` in the branch (T2) |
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
  one process.
- **Order warning.** If the host calls `UseAuthorization()` before `MapAdminKit`, the host policy
  has already run for the host endpoint selected in step 1. AdminKit cannot undo that. The branch
  logs a warning once when `HttpContext.Items` holds the marker of the authorization middleware
  (spike S11). The getting-started guide (#10) says to call `MapAdminKit` first.
- **`IAdminContext`.** Scoped. In a request: actor from the `AdminKit` principal
  (`ClaimTypes.NameIdentifier`, `ClaimTypes.Name`; #4 defines the claims), else
  `AdminActor.Anonymous`; IP from `Connection.RemoteIpAddress`; correlation ID from
  `Activity.Current?.TraceId` or `TraceIdentifier`. In a circuit (the DI scope is the circuit): the
  `CircuitHandler` captures the principal from `AuthenticationStateProvider` and the IP on circuit
  start (spike S7). It never reads `IHttpContextAccessor` later. The CLI uses
  `AdminActor.System("cli")`. A new correlation ID per action comes with the action runner (#7)
  through an internal setter.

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
  system actor (`system:cli`) is not a `uuid`. Open question Q2.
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
- `--grant-to <role>` runs after the migration, in its own transaction: `GRANT USAGE ON SCHEMA
  admin`, `GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA admin`,
  `GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA admin`. #6 narrows `audit_entries` to
  `SELECT, INSERT, DELETE`. The SQL text is constant: the role name goes in as a parameter
  (`set_config('adminkit.grant_to', @role, true)`) and a `DO` block quotes it with
  `format('%I', ...)`. So there is no string-built SQL (no CA2100, no injection). The role must
  exist; else the command fails with a clear message.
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
| `jwt` | JWT bearer as default scheme (symmetric test key made in the test), `FallbackPolicy = RequireAuthenticatedUser`, `GET /api/me` |
| `blazor` | the host's own `MapRazorComponents<HostApp>().AddInteractiveServerRenderMode()` and `MapStaticAssets()` at the root |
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
  command fails because the role does not exist, and no other statement runs); uses
  `MigrationsConnectionString` when set. One out-of-process test runs
  `dotnet AdminKit.TestHost.dll admin-kit migrate` and checks the exit code.
- **Startup option.** `ApplyMigrationsOnStart = true`: the first request after start finds the
  tables. Two hosts start at the same time on one empty database: both start, one migration.
- **Start validation.** No `UseNpgsql`; bad connection string; `AddAdminKit` without
  `MapAdminKit`; `MapAdminKit` twice; bad prefix. Each fails with the expected exception type and
  message.
- **Fallback host (T3).** `GET /admin/` without cookie: 302 to `/admin/login`, not the host
  `index.html`. With cookie: 200, shell HTML with `<base href="/admin/">` and the Dashboard link.
  `GET /admin/nope` with cookie: the admin 404 page, not the host fallback.
  `GET /admin/_framework/blazor.web.js` and the MudBlazor CSS under `/admin/_content/`: 200 without
  cookie. `GET /other`: the host catch-all still answers.
- **JWT host (T2).** After `AddAdminKit` the default authenticate scheme is still the bearer
  scheme. A valid JWT on `/admin/`: 302 to login (no admin access). A valid JWT on
  `POST /admin/_blazor/negotiate`: denied. The admin cookie on `/api/me`: 401. A JWT on `/api/me`:
  200. Admin static assets: 200 without any credential, despite the host fallback policy. The
  admin cookie on negotiate: 200, and a SignalR handshake on `/admin/_blazor` succeeds
  (TestServer WebSocket client).
- **Blazor host.** `/` renders the host app; `/admin/` (with cookie) renders the admin shell;
  `/_blazor/negotiate` (host hub) works without a cookie; `/admin/_blazor/negotiate` without
  cookie is denied.
- **Localized host.** The shell shows the English strings, not resource keys.
- **Admin context.** An admin endpoint test probe (test host only) returns `IAdminContext` values:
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
| S2 | Two `MapRazorComponents` roots with `AddInteractiveServerRenderMode` in one app (host `/_blazor`, admin `/admin/_blazor`) both render and connect | Document "one Blazor app per host" as a limit; ask the maintainer |
| S3 | `MapStaticAssets()` in the branch serves `_framework/blazor.web.js`, `_content/MudBlazor/*` and fingerprinted URLs under the prefix; `@Assets[...]` and `<ImportMap />` resolve under `PathBase`; the manifest is found under `WebApplicationFactory` | `UseStaticFiles` with the static web assets file provider in the branch |
| S4 | `RequireAuthorization` on `MapRazorComponents` applies to the hub and negotiate endpoints | Convention that adds the policy to endpoints whose metadata is the hub |
| S5 | The Razor compiler cannot make a `.razor` component `internal` (generated `public partial class`) | See R5 |
| S6 | EF Core 10 + Npgsql: migration lock; the history table schema is created; the design-time factory in the startup project is found; per-unit connections do not create new internal service providers | Advisory lock; explicit `EnsureSchema`; factory in `AdminKit` (internal) |
| S7 | A `CircuitHandler` can read the principal and the remote IP at circuit start | Capture the IP in the prerender pass and pass it as persisted component state |
| S8 | `IHostedLifecycleService.StartingAsync` runs before the server accepts requests | Run the migration in `MapAdminKit`'s startup path (`IStartupFilter`) |
| S9 | `ResourceLocation` + `RootNamespace` assembly attributes override the host's `ResourcesPath` | Own `IStringLocalizerFactory` for AdminKit types only |
| S10 | Cookie options are first built after `MapAdminKit` sets the prefix | Prefix on `AdminKitOptions` too, with a check that both are equal |
| S11 | The authorization middleware leaves a marker in `HttpContext.Items` that the branch can read | No warning; only the guide |

Other risks:

- **R5: public shell components.** If S5 confirms that `.razor` components are always public,
  the layout, nav menu, dashboard and root become public types and `PublicAPI` lines. ADR-0009
  says page layout is not public API. Options: (a) keep them `.razor`, in namespace
  `AdminKit.Shell` with `[EditorBrowsable(Never)]` and a CHANGELOG note that they are not a
  contract; (b) write them as internal C# `ComponentBase` classes. Open question Q3.
- **Host circuit options are global.** `CircuitOptions` and `HubOptions` of the host apply to
  admin circuits too (for example `DetailedErrors`). Documented in #10; no fix in #3.
- **Sticky sessions.** More than one instance needs sticky sessions for `{prefix}/_blazor` and
  shared Data Protection keys. Documented in #10.
- **MudBlazor version.** `AddMudServices` uses `TryAdd`; a host with another MudBlazor major
  fails at build (NuGet). ADR-0002 accepts this.
- **Pre-release migrations.** Until 0.1.0 is tagged no migration is shipped. Open question Q2.

## 11. PR split

Too large for one reviewable PR. Two PRs, both closing parts of #3 (the second closes it):

1. **Spike** (no PR to `main`): results added to this file in a follow-up commit of this plan PR.
2. **PR 1: options, database and CLI.** `AdminKit.Abstractions` (`IAdminContext`, `AdminActor`,
   `AdminActorKind`, `IAdminUnitOfWork`), `AddAdminKit` (options, data source, validation, hosted
   service), `AdminKitDbContext`, snake_case convention, `InitialCreate`, unit of work,
   `RunAdminKitCommandsAsync` + `migrate --grant-to`, `ApplyMigrationsOnStart`,
   `tools/AdminKit.DesignHost`, `.config/dotnet-tools.json`, `tests/AdminKit.TestHost` (scenario
   `plain`), unit tests and the migration, CLI, startup and validation integration tests.
   `MapAdminKit` is not in this PR, so the "AddAdminKit without MapAdminKit" check comes in PR 2.
3. **PR 2: pipeline and shell.** `MapAdminKit` and the branch, cookie scheme and policy,
   `IAdminContext` implementation and circuit handler, MudBlazor, shell components, `AdminPage`,
   resources, removal of `AdminKitVersion`, sample update, the other test host scenarios and the
   pipeline, JWT, Blazor host, localization and bUnit tests.

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry, `PublicAPI.Unshipped.txt`
lines, `docs/architecture.md` updated where this plan adds a detail (the `settings.updated_by`
type, `AdminActorKind`, the `__GlobalEndpointRouteBuilder` step, `AllowAnonymous` on static
assets, the CLI exit codes).

## 12. Open questions for the maintainer

- **Q1.** Cookie scheme and `AdminKit` policy in #3 (deny by default, `{prefix}/login` is 404
  until #4), with sign-in in #4. Is this split correct?
- **Q2.** First migration with table `settings` (`updated_by text`), so the migration is not
  empty. And: may unreleased migrations be squashed into one `InitialCreate` before 0.1.0?
- **Q3.** If `.razor` components cannot be internal (S5): public `AdminKit.Shell` types marked
  "not a contract" (a), or internal C# classes (b)?
- **Q4.** Extension methods in the framework namespaces (`Microsoft.Extensions.DependencyInjection`,
  `Microsoft.AspNetCore.Builder`, `Microsoft.Extensions.Hosting`), or in `AdminKit`?
- **Q5.** `UseNpgsql(string)` only, or also `UseNpgsql(NpgsqlDataSource)` (a host that builds its
  data source with its own settings, for example a password provider)?
- **Q6.** `IAdminContext` has no real consumer in #3 (only tests). Keep it in #3 with the pipeline
  work, or move it to #4?
