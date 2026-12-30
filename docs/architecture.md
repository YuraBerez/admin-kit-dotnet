# Architecture

AdminKit is an embeddable admin panel for ASP.NET Core backends. The host adds it with two calls:

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(builder.Configuration.GetConnectionString("Main")!))
    .AddUserStore<CustomerStore>("customer")   // #8; the other parameters are set by #8
    .AddModule<SupportModule>();

app.MapAdminKit("/admin");
```

The admin runs in the host process, next to the host's own API. It has its own admin accounts,
its own sign-in, its own tables (schema `admin`) and its own UI. It reaches the host's data only
through contracts that the host implements (`IAdminUserStore`, modules, registered entities).

## Goals and non-goals

| Goals (0.x) | Non-goals |
|---|---|
| Add an admin to an existing backend with two calls and one migration step | A separate admin service or a hosted (SaaS) admin |
| Admin accounts separate from app users, with MFA and lockout | Single sign-on for admins (OIDC) in 0.x; it comes later as a separate package |
| Permission-based roles: built-in and custom | Row-level or tenant-level data security; multi-tenant admins |
| Append-only audit of every admin write action | A general-purpose reporting or BI tool |
| Manage app users of several types through host-implemented stores | Read or set app user passwords, tokens or secrets |
| One module API for built-in and third-party modules | A plugin system that loads assemblies at run time |
| Subscriptions and access on top of StoreBilling (App Store, Google Play, Stripe) | Create or edit products in App Store Connect, Google Play Console or Stripe |
| Entity CRUD from code registration (v0.4) | A visual schema designer or code generation |
| English UI with every string in resources | Translations in 0.x |
| PostgreSQL | Other databases |
| Browser access to the admin | API tokens for admin endpoints in 0.x |

## Dependency ranges

The supported range of each dependency (ADR-0008, ADR-0020). The floor is the lowest version that CI
restores and tests. A range is bounded by the next major version.

| Package | Used by | Range | Notes |
|---|---|---|---|
| MudBlazor | AdminKit | `[9.17.0, 10.0.0)` | CI runs the tests on 9.17.0 and on the newest 9.x |
| Microsoft.EntityFrameworkCore.Relational | AdminKit | `[10.0.16, 11.0.0)` | stays on .NET major 10 |
| Npgsql.EntityFrameworkCore.PostgreSQL | AdminKit.PostgreSql | `[10.0.4, 11.0.0)` | brings Npgsql |
| Microsoft.EntityFrameworkCore.SqlServer | AdminKit.SqlServer | `[10.0.16, 11.0.0)` | brings Microsoft.Data.SqlClient |
| Microsoft.EntityFrameworkCore.Sqlite | AdminKit.Sqlite | `[10.0.16, 11.0.0)` | brings Microsoft.Data.Sqlite |
| Azure.Storage.Blobs | AdminKit.Files.AzureBlob | `[12.30.2, 13.0.0)` | |
| AWSSDK.S3 | AdminKit.Files.S3 | `[4.0.14, 5.0.0)` | |
| StoreBilling.Entitlements | AdminKit.StoreBilling | `[1.2.0, 2.0.0)` | |
| Net.Codecrete.QrCodeGenerator | AdminKit | `3.2.1` (pinned) | no package dependencies |

**MudBlazor support.** AdminKit 1.x supports MudBlazor 9.17.0 and every later 9.x release. No public
signature exposes a MudBlazor type (ADR-0002), so a host that uses its own MudBlazor components
only needs a version in this range. A host on MudBlazor 8.x or older must upgrade it first. The
floor moves only in a minor release of AdminKit, for a security advisory or an API that AdminKit
needs, with an ADR-0008 amendment and the CHANGELOG text "Requires MudBlazor x.y.z or later"
(ADR-0020). MudBlazor 10 is a new major version of AdminKit unless the API that AdminKit uses does
not change. Dependabot ignores the ranged packages; change a range by hand.

## Packages

```text
                 host application (users, domain data, own API and auth)
   implements IAdminUserStore · writes IAdminModule · calls AddAdminKit / MapAdminKit
┌──────────────────────────────────┴───────────────────────────────────┐
│ AdminKit.Abstractions — framework reference Microsoft.AspNetCore.App │
│  IAdminModule · IAdminModuleBuilder · IAdminUserStore · permissions  │
│  IAdminContext · IAdminAuthorization · IAdminAuditLog · events       │
└──────────────────────────────────┬───────────────────────────────────┘
┌──────────────────────────────────┴───────────────────────────────────┐
│ AdminKit — Razor Class Library                                       │
│  AddAdminKit · MapAdminKit · shell (layout, menu, dashboard)         │
│  admin auth (cookie, TOTP, lockout, setup) · roles · audit           │
│  users module · entities (host DbContext) · wrapper components       │
│  AdminKitDbContext (schema admin)                                    │
│  deps: MudBlazor, EF Core relational, QR encoder (ADR-0008)          │
│  no database driver: one provider package (ADR-0012)                 │
└───────────────┬──────────────────────────────────────┬───────────────┘
┌───────────────┴───────────────────┐ ┌────────────────┴──────────────────┐
│ AdminKit.Identity                 │ │ AdminKit.StoreBilling (v0.2)      │
│ IAdminUserStore over              │ │ UI over StoreBilling.Entitlements:│
│ UserManager<TUser>                │ │ catalog mapping, grants, purchases│
│ deps: Abstractions only           │ │ deps: AdminKit, StoreBilling.*    │
└───────────────────────────────────┘ └───────────────────────────────────┘
```

Database provider packages (ADR-0012), one for each host: `AdminKit.PostgreSql`
(`o.UsePostgreSql`), `AdminKit.SqlServer` (`o.UseSqlServer`), `AdminKit.Sqlite` (`o.UseSqlite`). Each
has the internal dialect of its database and its own migrations, and references its EF Core
provider and the core with an exact version. See [Database providers](#database-providers).

`AdminKit.Mcp` (ADR-0024) is the MCP server for AI agents: an endpoint in the admin branch with its
own bearer scheme, personal tokens, and tools that call the same admin services as the pages. Host
guide: [mcp.md](mcp.md).

All packages ship with the same version number. Later packages (A/B tests, see #15; admin SSO) use the same module API. `AdminKit.Files` (files module, #88) is the
first package that does not touch the database; see [Files](#files-v05).

| Version | Scope | Issues |
|---|---|---|
| 0.1 | Core, admin auth, roles, audit, module API, users module, Identity adapter, sample | #1–#11 |
| 0.2 | `AdminKit.StoreBilling`: App Store and Google Play | #12 |
| 0.3 | Stripe subscriptions and one-time purchases in the same module | #13 |
| 0.4 | Entity CRUD from code registration | #14 |
| later | Feature flags, remote config, A/B tests (with client endpoints, segments, outbox); admin SSO | #15 |

## Runtime picture

```text
                         HTTPS
                           │
┌──────────────────────────┴────────────────────────────────────────────┐
│ host process                                                          │
│  host middleware (forwarded headers, exceptions, HTTPS, CORS, ...)    │
│  global UseRouting (may already select a host endpoint)               │
│        │                                                              │
│        ├── /admin/** ──► AdminKit branch (app.Map("/admin"))          │
│        │     clear the selected endpoint and route values             │
│        │     security headers (CSP, frame-ancestors, HSTS)            │
│        │     optional host and IP allowlist                           │
│        │     UseRouting · authentication: scheme "AdminKit"           │
│        │     (cookie, path /admin) · authorization · antiforgery      │
│        │     rate limit on sign-in                                    │
│        │     static assets · Razor components · Blazor hub            │
│        │     admin endpoints of modules (cookie + permission)         │
│        │                                                              │
│        └── /api/** ──► host endpoints (host scheme, for example JWT)  │
│                                                                       │
│  DI: AdminKitDbContext · module DbContexts · IAdminUserStore per type │
└──────────────────────────┬────────────────────────────────────────────┘
                           │ one database, two schemas
                ┌──────────┴──────────┐
                │ PostgreSQL          │
                │  host schema(s)     │
                │  admin (AdminKit)   │
                └─────────────────────┘
```

- `MapAdminKit(prefix)` creates a pipeline branch. The admin middleware (headers, scheme,
  antiforgery) applies only inside the branch. The host's own endpoints do not change.
- `WebApplication` runs routing before the branch. A host fallback (`MapFallbackToFile`) or a
  catch-all route can already be selected for `/admin/users`. So the first step of the branch is
  `context.SetEndpoint(null)` and `Request.RouteValues.Clear()`. Then the branch removes
  `__GlobalEndpointRouteBuilder` from its properties and runs its own `UseRouting`, so the admin
  routes are in an own route table, not in the host's.
- **Order rule.** `MapAdminKit` throws when the host already called `UseAuthorization()`
  (`app.Properties` has `__AuthorizationMiddlewareSet`). A host `UseAuthentication()` before it is
  allowed: the branch replaces `HttpContext.User`.
- **Guard endpoint.** When the host does not call `UseAuthentication`/`UseAuthorization`,
  `WebApplication` adds them before the branch. So `MapAdminKit` also maps one endpoint in the
  host's route table: `{prefix}/{**path}`, `AllowAnonymous`, display name `AdminKit branch guard`,
  excluded from the OpenAPI document. Its literal first segment wins over a host `/{**slug}`
  catch-all and over `MapFallback*`, so a host fallback policy does not block the admin paths. It
  never runs: the branch is terminal and clears it. A host route with a more specific literal
  under the prefix (for example `/admin/health`) still wins; do not map host routes under the
  prefix.
- The branch authenticates with the `AdminKit` scheme only (not `UseAuthentication()`, which uses
  the host's default scheme). It first sets `IAuthenticationFeature` to the branch path base, so the
  login redirect goes to `{host PathBase}{prefix}/login` and the cookie gets
  `Path={host PathBase}{prefix}`.
- **Branch endpoints (internal seam, ADR-0024).** A friend assembly (AdminKit.Mcp) registers an
  `AdminBranchEndpoint`: a pattern `/adminkit_<id>` below the prefix, a bearer scheme, a policy
  and a map callback. Without a registration every step below runs as before. For each
  registration the branch maps a group at the pattern with the `McpEndpointMarker` metadata and
  the policy, and a marked catch-all `{pattern}/{**rest}` (no route constraint, no method
  metadata, order 0) that answers `404` with no body. The literal first segment wins on
  precedence against every unmarked route whose first segment is a parameter, a catch-all or a
  complex segment, so every path and method below the pattern selects a marked endpoint. After
  the mapping, a start check reads the final route table of the branch and stops the start for an
  unmarked route that can win below a pattern: a first literal segment equal to the pattern
  (case ignored), or an order below 0 without a different first literal. This also refuses a host
  static file under `wwwroot/adminkit_mcp/`. A module page cannot be there: its routes start with
  its module ID, and `adminkit_*` IDs are reserved.
- **Step 5** selects its path from the endpoint metadata that routing set, never from the path
  text. A marked endpoint takes the bearer path: an `Origin` header gives `403`; any request cookie
  whose name starts with `__Secure-AdminKit` (case ignored, also the chunks without the base
  cookie) gives `401` with `WWW-Authenticate: Bearer error="invalid_request"` and no body; else
  only the scheme of the marker is authenticated, its principal (or an anonymous one) becomes
  `HttpContext.User` and is captured. The cookie handler never runs there, so there is no login
  redirect and no renewal. Every other endpoint takes the cookie path, which fails closed: a
  marked endpoint, or a path whose first segment is a registered pattern (a host matcher policy can
  make a lower route win), gets `401` and no capture.
- **Principal guard.** Directly after `UseAuthorization`, on a marked endpoint, `HttpContext.User`
  must be the object that the bearer path captured, else `401` with `WWW-Authenticate: Bearer`
  and the endpoint does not run. The authorization step authenticates the scheme again; a handler
  that derives from `AuthenticationHandler<T>` returns its kept result, so the object is the same.
  The guard also returns `401` for an anonymous endpoint below the MCP pattern (`[AllowAnonymous]` still replaces `User`), so no anonymous endpoint may live there.
  A host `IClaimsTransformation` that returns a new principal (the clone pattern) gives a second
  object, so such a host is refused on the bearer path (fail closed). The cookie path keeps the
  first principal, as before.
- Static assets: `MapStaticAssets()` in the branch maps the host's manifest. Only the files that
  the admin shell loads (`_framework/blazor.web.*`, `_content/AdminKit/*`, `_content/MudBlazor/*`) are `AllowAnonymous`, so a host
  fallback policy does not block them. Every other file under the prefix (for example a host
  `index.html`) requires the `AdminKit` policy, so the branch never opens a file that the host
  protects.
- 404 inside the shell: the branch re-executes an admin path that matches no endpoint to the
  shell's not-found page (`{prefix}/not-found`, `UseStatusCodePagesWithReExecute` in a new scope).
  The page is anonymous and static (`[ExcludeFromInteractiveRouting]`), so an unknown path gives
  404 and not a redirect to the login page. For an anonymous user the layout shows no menu, and
  the shell has no import map (it would list the host's JS files). A status from an endpoint (the hub's 401, an
  antiforgery 400) keeps its own response.
- The branch endpoint data sources are added to the shared `RouteOptions.EndpointDataSources`, so
  the host's OpenAPI document can see admin minimal-API endpoints. Every minimal-API endpoint
  that AdminKit maps gets `.ExcludeFromDescription()`.
- A host that calls `UsePathBase` must call `UseAuthentication()` and `UseAuthorization()` itself,
  after `MapAdminKit`. The implicit middleware that `WebApplication` adds runs before
  `UsePathBase`, so with a host fallback policy the admin paths get 401.
- The admin never sets the default authentication scheme. Every admin endpoint, page and the
  Blazor hub (`/admin/_blazor`) require the `AdminKit` policy, which names the `AdminKit` scheme.
  So the circuit's `HttpContext.User` comes from the admin cookie, never from the host's default
  scheme, and a host with JWT bearer as default keeps working (#3).
- **Default-scheme rule.** A host with exactly one scheme and no default (for example
  `AddAuthentication().AddJwtBearer()`) uses that scheme as the implicit default. The `AdminKit`
  scheme would remove it, so AdminKit sets `DefaultScheme` to the one host scheme when the host
  set no `DefaultScheme`, `DefaultAuthenticateScheme` or `DefaultChallengeScheme`. In every other
  case, and when the switch `Microsoft.AspNetCore.Authentication.SuppressAutoDefaultScheme` is
  set, it changes nothing. A host with no scheme of its own gets `AdminKit` as its implicit
  default (the only scheme): a host endpoint that requires authorization without a scheme then
  challenges to the admin login page instead of throwing. The admin cookie is valid only for
  requests under the prefix, so it never authenticates a host endpoint. The scheme of each
  branch endpoint counts as an AdminKit scheme, not a host scheme. A host with no scheme of its
  own and a branch endpoint gets only `DefaultChallengeScheme = AdminKit` (forbid falls back to
  it): the admin login stays its challenge, but it has no default authenticate scheme, so the
  host's `UseAuthentication` never runs the cookie handler before the branch.
- **Start checks of a branch endpoint.** The pattern is one literal segment in the reserved prefix;
  no two registrations share a pattern or a scheme; the scheme is registered, is not `AdminKit`
  and is none of the six `AuthenticationOptions.Default*Scheme` values; with a registration,
  `DefaultScheme` and `DefaultAuthenticateScheme` are not `AdminKit`; the policy exists, names
  only the scheme and requires an authenticated user. Not detected: a host default policy scheme
  (`AddPolicyScheme`) that forwards to `AdminKit`. Such a host authenticates the admin cookie
  before the branch on every path under the prefix; do not forward a default scheme to `AdminKit`.
- The login redirect and the cookie path use the configured prefix, not the casing of the request
  (`/ADMIN/...` still gives `Path=/admin`).
- Blazor Interactive Server keeps a SignalR circuit per browser tab. With more than one instance,
  the host needs sticky sessions (or a SignalR service) for the admin path, and shared Data
  Protection keys for the cookie.

### Client IP and forwarded headers

The IP allowlist, the sign-in rate limit and the audit use `HttpContext.Connection.RemoteIpAddress`.
AdminKit never reads `X-Forwarded-For` itself. Behind a proxy, the host runs
`UseForwardedHeaders` before `MapAdminKit` and sets `KnownProxies` or `KnownNetworks` to its real
proxies only. If the host trusts every source, a client can fake its IP and pass the allowlist.
AdminKit logs a warning on start when the allowlist is on and forwarded headers trust every
source (it reads the registered `ForwardedHeadersOptions`; options given inline to
`UseForwardedHeaders(new ForwardedHeadersOptions { ... })` are not visible to it). In a circuit,
the IP is the one captured when the circuit started.

### Host and IP allowlist

- `o.RequireHost("admin.example.com", ...)`: an admin request with another `Host` gets 404 (empty,
  before authentication and before the 404 page). The rules are those of `RequireHost` endpoint
  metadata: `name` matches every port, `name:port` one port (the default port of the scheme when
  the header has none), `name:*` every port, `*.example.com` every subdomain (not
  `example.com`). The `Host` header comes from the client, so this is not access control on its
  own when clients can reach the application without the proxy that routes by host name.
- `o.AllowNetworks("10.0.0.0/8", "2001:db8::/32", ...)`: an admin request from a
  `RemoteIpAddress` outside every network gets 404. An IPv4-mapped IPv6 address is checked as
  IPv4. A value that is not CIDR, or has bits set after the prefix (`10.0.0.1/8`), stops the start.
- Both can be called many times (the names and networks add up); a request must match both
  lists when both are set. Host endpoints outside the prefix do not change.
- When AdminKit is the host's implicit default scheme, the host's authentication validates the
  admin cookie before the branch. For a request that the allowlist or the `Sec-Fetch-Site` check
  refuses, `OnValidatePrincipal` rejects the principal first: no stamp check (no database read),
  no renewal, and the cookie is not deleted. The cookie handler only decrypts the ticket.

## Request and auth flow

1. The browser requests `/admin/users`. The branch clears a host endpoint, adds security
   headers and checks the optional host and IP allowlist.
2. The `AdminKit` cookie handler authenticates the request. The cookie has `Path=/admin`,
   `HttpOnly`, `Secure`, `SameSite=Strict`, a short sliding lifetime, an absolute limit, the
   security stamp and an `amr` claim (`pwd`, or `pwd mfa` after a TOTP or recovery code step).
3. No valid cookie: a redirect to `/admin/login`. All pages before and around sign-in are static
   server-rendered (SSR) form posts with `[ExcludeFromInteractiveRouting]` and
   `<AntiforgeryToken/>`: login, TOTP, MFA enrollment, recovery code, setup token, invitation
   accept and sign-out. A cookie sign-in needs an HTTP response, so it cannot run in a circuit,
   and the hub requires sign-in. These pages use plain `EditForm` and `InputText`, because
   MudBlazor inputs do not bind in static SSR forms. The login page checks the password, the
   lockout state and then TOTP. An admin without TOTP goes to enrollment first (MFA is required
   for every admin by default).
4. Valid cookie: the principal holds the admin ID, the security stamp and `amr`, not the
   permissions. `IAdminAuthorization` reads the current permission set of the admin from the
   database. Views (router, menu, `AdminAuthorizeView`, endpoint authorization) use an in-memory
   cache of 10 seconds per instance, cleared after the commit of a role change on that instance.
   A check inside an active `IAdminUnitOfWork` (every write) reads the database in that
   transaction and never the cache. So a role change takes effect without a restart and without
   a new sign-in; another instance denies the next write at once and hides pages after at most
   10 seconds.
5. The page has `[AdminPermission("users.customer.read")]` (exactly one access attribute per page;
   `[AdminAnyAdmin]` and `[AllowAnonymous]` only on AdminKit's own pages, checked on start). The
   endpoint check covers the first SSR request and redirects a denied admin to
   `{prefix}/access-denied` (with `reason=mfa` for a missing MFA session). The router's own route
   view calls the same evaluator before render (`AuthorizeRouteView` ignores the requirement of
   the attribute). The menu shows only items that the admin can open. A hidden menu item is never
   the only check.
6. The page starts interactive mode and opens the circuit on `/admin/_blazor` (requires the
   `AdminKit` policy). A `CircuitHandler` fills the `IAdminContext` of the circuit. The circuit
   revalidates the security stamp every few minutes. A deactivated admin or a "sign out
   everywhere" ends the circuit.
7. Every action (button, row action, admin endpoint) calls `IAdminAuthorization` again at the
   moment of the action. It does not trust the state at render time. A sensitive permission also
   needs `mfa` in the session's `amr`.
8. Audit (see "Audit and transactions"): a change in schema `admin` and its audit entry commit in
   one transaction. A call to a host store writes an "attempted" entry before the call and a
   result entry after it.
9. After the commit, the action publishes events (`UserBlocked`, `AccessGranted`) on the
   in-process event bus.

### Sign-in and session (detail)

- **Pages.** `/login`, `/login/mfa`, `/login/recovery`, `/login/enroll` and `/logout` are static
  SSR pages with their own plain layout (no MudBlazor input). A full POST and a 302, so a new
  cookie applies to the next request. Every form has an antiforgery token; a POST without a
  valid token gets 400.
- **Pending sign-in.** A pending sign-in for the enrollment clears `totp_pending_secret`, so each
  new enrollment shows a new key. The password step sets only the cookie `__Secure-AdminKit.Pending`
  (`HttpOnly`, `Secure`, `SameSite=Strict`, path = admin path base, 10 minutes), protected with
  Data Protection (purpose `AdminKit.PendingSignIn.v1`): admin ID, stamp, nonce, step (`mfa` or
  `enroll`), return URL, expiry. The SHA-256 of the nonce and the step are on the admin row
  (`pending_sign_in_hash`, `pending_sign_in_step`); a newer password step replaces them. A page
  accepts the cookie only for its own step, an active admin, the same stamp and the stored nonce.
  The step that completes the sign-in clears the nonce in the same statement as its success
  write, so a pending cookie completes one sign-in.
- **Return URL.** `ReturnUrl` is kept only as a local path under `{host PathBase}{prefix}` with
  no `//`, `\`, control character, `.` or `..` segment after one percent-decode; else the
  dashboard. It goes into the pending cookie, not into a form field.
- **Cookie.** A browser session cookie. `ExpireTimeSpan = Session.IdleTimeout`, sliding. Claims:
  admin ID, name, email, `adminkit:stamp`, `adminkit:auth_time` (Unix seconds), `adminkit:sid`
  (the stored session, see "Stored sessions") and one `amr` per method. A new value at every sign-in.
- **Validation** (`OnValidatePrincipal`, also when AdminKit is the host's implicit default
  scheme and the cookie is read before the branch): `auth_time` older than
  `Session.AbsoluteTimeout`, or `Mfa = Required` without `mfa`, ends the session. Once per
  `Session.SecurityStampValidationInterval` (the check time is a ticket property) the stamp and
  `is_active` are read; a difference ends the session and deletes the cookie.
- **Stored sessions** (table `admin_sessions`). Every sign-in writes one row: the session ID
  (the `adminkit:sid` claim), the admin, the sign-in time, the last activity (kept to the minute),
  the absolute expiry, the security stamp of the session, a device text such as "Firefox on
  Windows" and the sign-in IP address with its host part cleared (IPv4 `/24`, IPv6 `/48`). The raw
  user agent and the full address are not stored. At every request the validation asks
  `IAdminSessionRegistry` whether the row is active (not revoked, not expired). The answer is cached
  for 10 seconds (`AdminSessionCache`, the same rule as the permission cache); a revoke on this
  instance drops the answer after its commit, so it ends the session at the next request here, and
  another instance sees it after at most 10 seconds. A cookie without `adminkit:sid` (from before
  stored sessions) ends at its first request. A change of the own account moves the row to the new
  stamp, so the session lives on; a session whose stamp is not the stored stamp of the admin is dead
  and is not listed. A sign-in removes the ended rows of the admin that are more than a day old;
  deleting the admin deletes its rows.
- **Sessions list and forced sign-out.** `/profile/sessions` lists the active sessions of the
  signed-in admin (the current one is marked) and ends one or all other sessions. `/admins/{id}/sessions`
  does the same for another admin and needs `admins.manage` (a sensitive permission, so an MFA
  session); ending another admin's sessions also needs a permission set that covers the target's
  (rule A3). The current session is never ended from the list: sign out does that. Each end writes
  `admins.session.revoke` or `admins.session.revoke_all` to the audit log. A friend assembly can
  add a section below the list (`AdminSessionsSection`: a component type and an order). Both pages
  render the sections by order with `DynamicComponent` and one parameter `AdminId` (null on
  `/profile/sessions`); the section checks its own permission. A section type that is not a
  component with a `[Parameter] Guid? AdminId` stops the start.
- **401 rules.** Without a valid session, `/_blazor`, `/_session/keepalive` and every request
  that is not GET or HEAD get 401 (403 for access denied) without `Location`; a page GET gets the
  302 to the login page.
- **Circuits.** The circuit handler checks the session every 30 seconds with the same rules,
  plus the idle limit from the last user input. A failed check makes the circuit's admin
  anonymous (every check fails) and the layout loads the login page.
- **Activity and keep-alive.** User input (pointer, key, wheel, touch) is reported to the
  circuit by `_content/AdminKit/adminkit-session.js`, at most once per minute. The circuit's
  inbound activity is not used: in .NET 10 a render acknowledgement from the browser is inbound
  activity too, so a server push would keep an unused tab signed in. Every `IdleTimeout / 3`,
  when there was input after the last keep-alive, the layout calls
  `GET {prefix}/_session/keepalive` (204) with the header `X-AdminKit-Session: keepalive`. That
  request always renews the cookie; `auth_time` stays, so the absolute limit applies. Without the
  header it gives 400 and does not renew: a page of another origin cannot send the header without
  a CORS preflight. With a `Sec-Fetch-Site` of another origin the branch refuses it first (403).
- **Renewal only for the admin's own requests.** The cookie handler's own sliding renewal is off:
  it runs before `OnValidatePrincipal` for every request that carries the cookie, and the
  `SameSite=Strict` cookie also goes with every request of a same-site page on another origin
  (`app.example.com` against `admin.example.com`). AdminKit renews in `OnValidatePrincipal` with
  the same rule (less than half of `IdleTimeout` left), and also after a stamp check and on the
  keep-alive, only when `Sec-Fetch-Site` is absent, `same-origin` or `none`. A navigation from
  another origin is signed in, but does not extend the session.
- **Sign-out** (POST) deletes both cookies and renews the security stamp, so the other tabs and
  circuits of the browser (and other devices) end at their next stamp check.
- **Two stamps.** An admin has a security stamp (the sessions) and a token stamp (the MCP tokens of
  ADR-0024). `IAdminSecurityStamp.RenewAsync` renews both in one write: a password change or reset,
  "sign out everywhere", a role change, deactivate and reactivate, an MFA reset, and new recovery
  codes end the sessions and the tokens. The MFA enrollment writes both inline. Only the plain
  sign-out calls `RenewSessionsAsync`, which renews the security stamp only.
- **Cookie path.** The branch sets the authentication feature (`{host PathBase}{prefix}`) in its
  first step, so a cookie renewal from the host's implicit authentication on a 403 or 429 of an
  early branch step keeps the admin cookie path.
- **Hub `Origin` check** (T4), before authentication: a WebSocket upgrade and every non-GET or
  HEAD request need `Origin` equal to the request's own scheme, host and port; a GET or HEAD with
  `Origin` must be the own origin; a GET or HEAD without `Origin` is refused only when
  `Sec-Fetch-Site` is present and not `same-origin` (so long polling works). A proxy that ends
  TLS needs forwarded headers, else the own origin is `http://...` and the hub gets 403.
- **`Sec-Fetch-Site` check**, for every admin request, before authentication: a request with
  `Sec-Fetch-Site` present and not `same-origin` gets 403 (empty), except a top-level navigation
  (GET or HEAD with `Sec-Fetch-Mode: navigate` and `Sec-Fetch-Dest: document`), so links and
  bookmarks to the admin work. A frame, a form post, a script, an image or a fetch of another
  origin is refused. A request without the header (an old browser, a client that is not a
  browser) is not refused; the `SameSite=Strict` cookie, antiforgery and the hub `Origin` check
  stay the controls there.
- **Rate limit.** POSTs to the four sign-in forms: a fixed window of one minute,
  `SignIn.RateLimitPerMinute` per client address (IPv6 as /64), no queue, no global limit. Over
  the limit: 429 with `Retry-After`, no database work.

## Admin context

`IAdminContext` is the actor for authorization and audit. Nothing in AdminKit reads
`IHttpContextAccessor` in interactive components, because `HttpContext` is null or stale during
circuit events.

```csharp
public interface IAdminContext
{
    AdminActor Actor { get; }           // admin ID and display name, or a system actor
    bool IsMfaSession { get; }          // amr contains "mfa"
    IPAddress? RemoteIp { get; }
    string CorrelationId { get; }       // new for each action
}
```

| Where | Source |
|---|---|
| Admin endpoints and static SSR pages | `HttpContext` of the request |
| Interactive components (circuit) | `AdminAuthenticationState`, filled by a `CircuitHandler` from the hub request at circuit start (also the IP); a new correlation ID per action |
| Event handlers | The context of the action that published the event (copied into the dispatch) |
| Background jobs (retention, data protection key rotation) | System actor `system:<job>`; no IP |
| Command-line commands | System actor `system:cli`; no IP |

`AdminActor` has an `Id`, a `DisplayName` and an `AdminActorKind`: `Admin` (a signed-in admin),
`System` (`AdminActor.System("cli")` gives the ID `system:cli`) or `Anonymous`
(`AdminActor.Anonymous`, for example a failed sign-in before the admin is known).

`IAdminContext` is scoped. In Blazor Server the DI scope is the circuit, so the context lives as
long as the circuit and is captured at circuit start.

**Admin authentication state.** `AuthenticationStateProvider` is one scoped service for the whole
process, and a host Blazor app with Identity registers a provider that revalidates every circuit
against the host's user store. So the admin never reads it. An internal scoped
`AdminAuthenticationState` holds the admin principal: in a request it is the `HttpContext.User`
that the branch set; in a circuit the AdminKit `CircuitHandler` sets it from the hub request (the
hub requires the `AdminKit` policy). The interactive root `AdminRoutes` cascades its own
`Task<AuthenticationState>` from it, so the nearest value wins over a host
`AddCascadingAuthenticationState()`. The host provider can still run in an admin circuit; it
changes only its own state.

### Admin management, links and profile

- `/admins`, `/admins/invite`, `/admins/{id}` (interactive, `admins.manage`):
  `IAdminManagementService` lists admins and open invitations, and runs deactivate, reactivate,
  delete, unlock, reset MFA, sign out everywhere, password reset link, invite and revoke. Each
  action on another admin runs in one unit: caller check (E1), not the own account for deactivate
  and delete (A2), target set a subset of the caller's (A3), `EnsureNotLastSuperAdminAsync` before
  any write to the admin row (A1), a versioned write (A6), stamp renewal, audit entry.
- One-time links: invitations (`admin_invitations`) and password reset tokens (`admin_tokens`,
  `password_reset`, 24 hours, a new link ends the older one and the admin's sessions) are 32
  random bytes, base64url, stored as SHA-256. The link carries the token in the URL fragment
  (`/invite#t=...`, `/reset-password#t=...`); `adminkit-token.js` moves it into the token form.
  The pages work in two steps (token, then the form with the email read-only). The write takes the
  token row `FOR UPDATE` and uses it up in the same unit. An invitation accept checks the inviter
  again (`EnsureInviterCanAssignAsync`). Every token that is not valid gives one message.
- `/setup` exists only while no active admin has the SuperAdmin role (404 else). It takes the
  SuperAdmin role row lock, checks again, and uses up the setup token in the same unit.
- `/step-up` checks a TOTP code (attempt reservation, replay rule, pending sign-in nonce not
  touched) and signs in again with `amr=pwd mfa` and the same `auth_time`. Without an
  authenticator it sends the admin to `/profile/mfa`.
- `/profile`, `/profile/mfa`: display name, password change, (re-)enrollment through a new pending
  secret and a ticket bound to the stamp, new recovery codes, sign out the other sessions. A
  change that renews the stamp signs the current session in again with the same `auth_time`.

## Data model (schema `admin`)

Table and column names use `snake_case`. All times are UTC. IDs are UUID version 7 unless noted.
The store types below are the PostgreSQL types; [Database providers](#database-providers) gives
the SQL Server and SQLite types.

| Table | Purpose | Key columns |
|---|---|---|
| `admins` | Admin accounts | `id`, `email`, `normalized_email` (unique; trimmed, upper case), `display_name`, `password_hash`, `password_changed_at`, `security_stamp`, `token_stamp` (null until the first MCP token; a new value ends the MCP tokens, ADR-0024), `totp_secret` and `totp_pending_secret` (encrypted with Data Protection), `totp_last_time_step`, `mfa_enabled`, `pending_sign_in_hash`, `pending_sign_in_step`, `access_failed_count`, `lockout_end`, `is_active`, `deactivated_at`, `created_at`, `created_by` (`text`: an admin ID or a system actor), `last_sign_in_at`, `version` (concurrency token) |
| `admin_recovery_codes` | MFA recovery codes | `id`, `admin_id` (cascade delete), `code_hash` (unique per admin), `created_at`, `used_at` |
| `admin_invitations` | Invite links | `id`, `email`, `normalized_email` (one open invite per email: partial unique index), `role_ids` (`uuid[]`), `token_hash` (unique), `created_at`, `expires_at`, `created_by` (set null when the inviter is deleted), `accepted_at`, `accepted_admin_id`, `revoked_at`, `revoked_by` |
| `admin_tokens` | Single-use setup and password reset tokens | `id`, `purpose` (`setup`, `password_reset`), `admin_id` (null for `setup`; cascade delete), `token_hash` (unique), `created_at`, `created_by`, `expires_at`, `used_at` |
| `mcp_tokens` | Bearer tokens of the optional package AdminKit.Mcp (ADR-0024). Every provider ships the table; only AdminKit.Mcp reads or writes it | `id` (UUID v7), `admin_id` (cascade delete), `name` (at most 100), `token_hash` (SHA-256, unique), `prefix` (12 characters, display only), `security_stamp` (the token stamp of the admin at issue; mapped to `AdminMcpToken.TokenStamp`), `read_only`, `mfa_until` (null: never MFA-grade), `created_at`, `expires_at`, `last_used_at` (to the minute), `last_used_ip` (host part cleared), `revoked_at`, `revoked_by` (no foreign key); index (`admin_id`, `expires_at`) |
| `roles` | Built-in, code and custom roles | `id`, `name`, `normalized_name` (unique, upper invariant), `description`, `kind` (`built_in`, `code`, `custom`, check constraint), `created_at`, `updated_at`, `updated_by` (`text`), `version` (concurrency token), `code_removed_at` |
| `role_permissions` | Permissions of a custom or code role | `role_id` (cascade delete), `permission` |
| `admin_roles` | Role assignment | `admin_id` (cascade delete with the admin), `role_id` (restrict delete), `assigned_at`, `assigned_by` |
| `audit_entries` | Append-only audit | `id` (`bigint`, `GENERATED ALWAYS AS IDENTITY`), `occurred_at` (set by the insert trigger to the database `now()`), `actor_kind` (`admin`, `system`, `anonymous`), `actor_id`, `actor_name` (copy at write time), `ip` (`inet`), `action` (two to four lower-case segments, check constraint), `module` (first segment of `action`), `target_type`, `target_id`, `outcome` (`succeeded`, `failed`, `attempted`), `attempt_id` (in a result entry: the `id` of its `attempted` entry; no foreign key), `before` (`jsonb`), `after` (`jsonb`), `reason` (cut at 1,000 characters), `correlation_id`. Indexes: `(occurred_at, id)`, `(actor_id, id)`, `(target_type, target_id, id)`, `(module, action, id)`, `(correlation_id)`, `(attempt_id)` where not null |
| `code_role_sync` | One row: the last sync that wrote the code roles | `id` (always 1, check constraint), `process_started_at`, `roles_hash` (SHA-256 of the declared set), `synced_at` |
| `settings` | Admin and module settings | `key` (`text`), `value` (`jsonb`), `updated_at`, `updated_by` (`text`: an admin ID or a system actor such as `system:cli`) |
| `data_protection_keys` | Opt-in Data Protection key ring (see below) | `id`, `friendly_name`, `xml` |
| `feature_flag_overrides` | Admin values of feature flags (ADR-0014) | `key` (PK, the canonical key), `kind` (`declared`, `dynamic`, check), `value_schema` (JSON; null for `declared`, required for `dynamic`, check), `value_type` (`bool`, `string`, `integer`, `number`, `json`, check), `value`, `reason`, `updated_at`, `updated_by`, `version` (concurrency token) |

Rules:

- Built-in roles have no rows in `role_permissions`. Their permission sets come from code at
  start, so a new module permission reaches them without a migration. Their rows have fixed IDs
  (`...0001` SuperAdmin, `...0002` Admin, `...0003` Manager).
- A stored permission counts only while it is registered and is not SuperAdmin-only.
- Secrets (password hashes, TOTP secrets, token hashes) never go to `audit_entries` or to logs.
- A TOTP code is accepted only for a time step greater than `totp_last_time_step`, so a code
  cannot be used twice. The success write has the step condition in its `WHERE`, so two parallel
  posts of one code give one success.

Secrets at rest:

| Secret | Stored as |
|---|---|
| Password | `PasswordHasher` V3 (PBKDF2-HMAC-SHA512, 210,000 iterations; own options, not the host's `PasswordHasherOptions`). The text is NFC-normalized first. An older hash is replaced at the next sign-in |
| TOTP secret (live and pending) | 20 random bytes, protected with `IDataProtector` (purpose `AdminKit.TotpSecret.v1`). A secret that cannot be decrypted (key lost) is a sign-in result, not an error: the admin uses a recovery code |
| Recovery code | 16 Base32 characters (80 bits), shown as `XXXX-XXXX-XXXX-XXXX`; SHA-256 of the code in upper case without `-` and spaces |
| Setup, reset and invitation token; pending sign-in nonce | 32 random bytes, base64url; SHA-256 of the text |
| Security stamp | 32 random bytes, base64url (not a secret; a new value ends the other sessions) |

Attempt reservation and lockout: every password, TOTP and recovery code attempt for a known admin
first runs one `UPDATE ... RETURNING` that adds the attempt to `access_failed_count` and checks
`lockout_end` in the same statement, before any verify. No row means locked. So a parallel burst
cannot run more verifies than `o.SignIn.MaxFailedAttempts` (default 5) per lockout
(`o.SignIn.LockoutDuration`, default 15 minutes). An expired lockout starts a new count at 1.
Password, TOTP and recovery codes share the counter; only the step that completes a sign-in
resets it, so a known password does not buy new TOTP guesses. The password hasher runs once for
every outcome (a dummy hash for an unknown email or a locked account). The checks commit their own
transactions and throw inside an open `IAdminUnitOfWork` unit: a rollback of the caller must not
give a counted attempt back or keep a consumed recovery code.
- A package that stores data owns its own `DbContext` and migrations in schema `admin`, with a
  table prefix (ADR-0003).

### Migrations

- Migrations are forward-only. A shipped migration never changes.
- History tables are in schema `admin`: `admin.__migrations_history` for `AdminKitDbContext`, and
  `admin.__migrations_history_<module>` for each package with its own context. They never share
  the host's history table. (`AdminKit.StoreBilling` has no context and no migrations.)
- The host applies migrations with a startup option or with a command of its own executable:

```csharp
// Program.cs
if (await app.RunAdminKitCommandsAsync(args)) return;
```

```text
dotnet MyApi.dll admin-kit migrate [--grant-to <runtime-role>]
dotnet MyApi.dll admin-kit create-superadmin --email owner@example.com
dotnet MyApi.dll admin-kit setup-token --expires 30m
dotnet MyApi.dll admin-kit unlock --email owner@example.com
dotnet MyApi.dll admin-kit reset-mfa --email owner@example.com
dotnet MyApi.dll admin-kit reset-password --email owner@example.com
```

- Exit codes: 0 success; 1 failure (database error, role does not exist, options not valid);
  2 unknown command or bad arguments (usage on standard error). Arguments that do not start with
  `admin-kit` return false, and the host runs as usual. The options are checked before a command
  runs.
- `ApplyMigrationsOnStart` migrates in `IHostedLifecycleService.StartingAsync`, before the server
  accepts requests. A failed migration stops the start. Hosts that start at the same time are
  safe: the migration holds a session-level advisory lock with a fixed key on its own
  connection for the whole run. A waiting host has no command timeout on the lock, so it waits
  for a long migration of another host; cancellation still ends the wait. (EF Core locks the history table only per migration
  transaction, which does not stop a second host between two pending migrations.)
- Migrations and grants use `MigrationsConnectionString` when it is set, else the runtime
  connection string. After the migration (and the grant), `admin-kit migrate` and
  `ApplyMigrationsOnStart` sync the code roles on the runtime connection.
- `create-superadmin --email <e> [--display-name <n>]` reads the password from the environment
  variable `ADMINKIT_SUPERADMIN_PASSWORD` when it is set; else from standard input: twice without
  echo from a terminal, or one line from redirected input. It never accepts a password as an
  argument, because arguments are visible in the process list and in shell history: any
  `--password...` argument gives exit code 2 before any database work. An existing email
  (any case) or a password that fails the policy gives exit code 1. It is allowed when a
  SuperAdmin exists. The new SuperAdmin enrolls TOTP at the first sign-in.
- `setup-token [--expires 30m]` (5 minutes to 24 hours) works only when no active SuperAdmin
  exists (else exit code 1). It marks earlier unused setup tokens as used and prints the new
  token on standard output only; it is never logged.
- `unlock --email <e>` clears the lockout of one admin. It is the way back in when the only
  SuperAdmin is locked out. It does not change the security stamp.
- `reset-mfa --email <e>` removes the TOTP secrets and the recovery codes and renews the stamp;
  the next sign-in enrolls again. It is the way back in for an admin without the authenticator
  and the recovery codes.
- `reset-password --email <e>` sets a new password from `ADMINKIT_RESET_PASSWORD` or standard
  input (as `create-superadmin`), clears the lockout and renews the stamp.
- Every account command writes its audit entry (`admins.create` with `source=cli`,
  `setup.token.create`, `admins.unlock`, `admins.mfa.reset`, `admins.password.reset`) with the
  system actor `system:cli`, in the same transaction as the change.
- Password rules: at least `o.Password.MinLength` characters (default 12, 8 to 64; counted in text
  elements), at most 128, no composition rules, not the email or the display name, not in the
  built-in list of 1,000 common passwords.
- Until the permissions feature adds the roles tables, every active admin counts as a
  SuperAdmin: there are no roles and no permission checks yet. The permissions feature replaces
  this rule and assigns the SuperAdmin role in `create-superadmin`.

### Database roles

Recommended setup: two PostgreSQL roles (this section). SQL Server uses two database users with the
same split; SQLite has no roles. See [Database providers](#database-providers).

- **Migration role**: owns schema `admin`; used only by `admin-kit migrate`
  (`o.MigrationsConnectionString`).
- **Runtime role**: used by the running host. `--grant-to` gives it `USAGE` on schema `admin`,
  `SELECT`, `INSERT`, `UPDATE` and `DELETE` on the tables, `USAGE` and `SELECT` on the sequences,
  and only `SELECT`, `INSERT` and `DELETE` on `audit_entries` (the grant revokes `UPDATE`,
  `TRUNCATE`, `REFERENCES` and `TRIGGER` there after the table grant, on every run). It gets no rights on
  `admin.__migrations_history`: a changed row there would make a later migration run again or be
  skipped. It does not own the tables, so it cannot drop or disable a trigger.
- The grant takes a transaction-level advisory lock with a fixed key first, so hosts that start
  together do not grant at the same time (concurrent `GRANT` on one object fails in PostgreSQL).
- With `ApplyMigrationsOnStart` and a migration role, `o.MigrationsGrantTo = "<runtime-role>"`
  makes the same grant after every startup migration, so the new tables of an upgrade get the
  rights. Without it, AdminKit logs a warning at start. `MigrationsGrantTo` needs
  `MigrationsConnectionString`.
- Role checks for both: the name is not empty, is not `public` (any case: a grant to `PUBLIC`
  gives the rights to every role) and does not start with `pg_` (exit code 2). The role must exist
  in `pg_roles` (exit code 1). The role must not be the migration connection's own role or the
  owner of schema `admin` or its history table (exit code 2; at start, an options error when it
  is the user of `MigrationsConnectionString`, else a start failure). A one-role setup has
  nothing to grant, and the revoke on the history table would lock the owner out of it. The name never goes into the SQL text: it is a parameter, and
  `format('%I')` quotes it as one identifier.
- The role must also not be a superuser, have `CREATEROLE` (on PostgreSQL 15 and earlier it can
  grant itself the owner role; rejected on every version) or be a member
  (`pg_has_role(..., 'MEMBER')`, so also a member without `INHERIT`, which can `SET ROLE`) of the
  migration role, of the owner of schema `admin` or of the owner of the history or audit table:
  such a role can disable the audit triggers. Exit code 2 in the CLI; a start failure for
  `MigrationsGrantTo`. The minimum supported version is PostgreSQL 16.
- Start check (every start, also without `ApplyMigrationsOnStart`): one query on the runtime
  connection. A missing `audit_entries` table or no `INSERT` right (or no `USAGE` on the schema)
  stops the start with the command to run (fail closed: sign-in writes its entry in the sign-in
  transaction). A runtime role that is a superuser, has `CREATEROLE` or is a member of the table
  owner (also the one-role setup) gives a warning; an `UPDATE` right without owner rights gives a warning to grant
  again.

With one role for both, the audit triggers protect against bugs and the UI, not against code that
runs with the database role (modules have full trust, T14).

### Audit and transactions

- `audit_entries` is append-only. Row-level triggers reject every `UPDATE`, and reject a `DELETE`
  of a row newer than the minimum retention (90 days, fixed in the trigger function). A
  statement-level `BEFORE TRUNCATE` trigger rejects `TRUNCATE`. A guard error has `SQLSTATE`
  `42501`. The triggers apply to every role, the owner too; only the owner or a superuser can
  disable them.
- The `BEFORE INSERT` trigger sets `occurred_at` to the database `now()` (the transaction start),
  so a writer cannot backdate an entry, and sets `id` to the next value of the identity sequence.
  `GENERATED ALWAYS` alone still accepts an ID with `OVERRIDING SYSTEM VALUE`; a forged ID would
  break the log order and, as a future ID, block later inserts. No code path sets the ID.
- `IAdminAuditLog.WriteAsync` throws `InvalidOperationException` outside a unit of work (an entry
  must not commit without its change), and `ArgumentException` for a bad action, a value that is
  too long, or `Outcome = Attempted` (only the "attempted + result" helper writes an attempted
  entry). A failed insert throws, so the unit rolls back the change too.
- Redaction (T10) of `before` and `after`: a member with `[AdminAuditRedact]` is written as
  `***` without a call to its getter; a member name or dictionary key that, in lower case and
  without `_`, `-` and spaces, contains `password`, `passwd`, `passphrase`, `pwd`, `jwt`,
  `secret`, `token`, `apikey`, `privatekey`, `accesskey`, `signingkey`, `encryptionkey`, `hash`,
  `salt`, `otp`, `recovery`, `credential`, `connectionstring`, `authorization`, `cookie`, `nonce`
  or `pincode`, or ends with `pin`, is written as `***` (a C# member is checked by its C# name and
  by its JSON name, so `[JsonPropertyName]` does not hide it); bytes as
  `[bytes]`; nodes deeper than 8 as `[depth]`; cycles are ignored; enums are strings; JSON larger
  than 16 KB is replaced by `{"_truncated": true, "bytes": n}`; a serialization error stores
  `{"_error": "<exception type>"}` only. String values, `reason` and `target_id` are not scanned.
- Sign-in, account and command-line entries go through the internal auth audit hook to the same
  table, in the caller's unit. The credential checks commit their own units and refuse to run
  inside an open unit, so a failed sign-in, a failed MFA step and a lockout entry stay when the
  caller fails later.
- Retention (`AdminKitOptions.Audit.RetentionDays`): null by default (keep every entry); else 90
  to 3,650 days, checked on start. The job (a hosted service) runs 5 minutes after start, then
  every 24 hours, as the runtime role: the delete trigger refuses an entry newer than 90 days, and
  the job also uses at least 90 days. One instance runs at a time (session advisory lock). It
  deletes batches of 5,000 rows with a short pause between them, each in its own unit of work with its `audit.retention` entry
  (actor `system:audit-retention`, target `audit`, `after = {deleted, cutoff, olderThanDays}`),
  so a stop between batches leaves no deletion without its entry. A batch that deletes nothing
  writes no entry. A guard error (`42501`) stops the run and writes `audit.retention` `failed`
  with reason `guard`. The command line does not run the job.
- Every AdminKit `DbContext` in a scope (core and module contexts) shares one connection of the
  provider and one transaction through `IAdminUnitOfWork`. `IAdminAuditLog.WriteAsync` adds the entry to
  that unit of work. So a change in schema `admin` and its audit entry commit together, or not
  at all.
- A host store call (`IAdminUserStore`, StoreBilling) is outside this transaction.
  `IAdminAuditLog.WriteAroundAsync` (used by the action runner) commits an `attempted` entry in
  its own unit, runs the call, then commits a result entry whose `attempt_id` is the `id` of the
  attempt. With a result mapper (`Func<T, AdminAuditResult>`), the mapper decides `succeeded` or
  `failed` from the returned value and gives `after` and the reason, after the call; without one,
  a return is `succeeded`. An exception or a cancel gives `failed` with the exception type name,
  and the exception is thrown again. A mapper that throws or returns null after the call returned
  writes no result entry (the outcome is unknown; an error is logged), and the call result is
  returned. It throws inside a unit. No row is updated. An `attempted`
  entry without a result (the result write failed, or the process stopped) shows as "unknown
  outcome" on the audit page.

### Audit page

- Route `/audit`, permission `audit.read` (module `audit`, sensitive: an MFA session; granted to
  the built-in role Admin, not to Manager), menu entry "Audit log" in group `admin` (Administration). The built-in module `audit`
  registers the permission and the menu entry with `IAdminModule`, like the other built-in modules.
  Read-only: no edit, delete or export control (export is not in 0.1). Reading the page is not
  audited.
- `IAdminAuditReader` (internal, scoped) checks `audit.read` on every call and reads with
  `AsNoTracking`, outside a unit of work.
- Filters, all exact and combined with `AND`, in the query string (a link opens a filtered view,
  for example `/audit?targetType=admin&targetId=<id>`): time range (UTC), actor kind, actor ID,
  module, action, target type and ID, outcome (`succeeded`, `failed`, `attempted`, `unknown`),
  correlation ID, IP address or network (`ip <<= cidr`). A typed time stands for its whole unit:
  "to" ends before the next day, minute or second. An IPv4 filter also matches the IPv4-mapped
  IPv6 form (`::ffff:a.b.c.d`) of older rows; the writer stores such a client address as IPv4. A
  value that is not valid (also an `entry` that is not a number) is named in a warning, stays in its
  field with an error, and is not applied. Enter in a field applies the filters. No free-text search.
- Paging: keyset on (`occurred_at`, `id`), newest first, with a row value comparison
  (`(occurred_at, id) < (@t, @id)`), so a page is one range scan of the index
  `(occurred_at, id)`, also with a time range. Entries of one transaction have the same time; the
  `id` breaks the tie. The page is an `AdminDataTable` in cursor mode: 25, 50 or 100 rows from the
  pager (default 50), "Previous" and "Next" by the cursor of the older edge (the table keeps the
  cursors, not the URL); no total count. A filter change gives the table a new key and starts at
  the newest page. Times and the time filters use the admin time zone (`AdminFormat`).
- States: an `attempted` entry with a result entry shows "attempted"; without one it is
  "pending" for 5 minutes, then "unknown" (computed in the query with `NOT EXISTS` on
  `attempt_id`; no row is updated).
- `?entry=<id>` opens the detail panel: reason, correlation ID, IP, `before` and `after` as
  indented JSON with the changed top-level keys, and links between an attempt and its result.
  Every value is text with Razor encoding (no `MarkupString`); redacted values show as `***`, as
  stored.

### Data Protection keys: persistence check

TOTP secrets and admin cookies need a key ring that survives a restart. A start check reads
`IOptions<KeyManagementOptions>.Value.XmlRepository`:

- Set (`PersistKeysTo...`, an own repository): nothing to report.
- Not set on Azure App Service with app storage (`WEBSITE_INSTANCE_ID` set, and
  `WEBSITES_ENABLE_APP_SERVICE_STORAGE` not `false` on Windows or exactly `true` on Linux): an
  information line; the default repository is the shared `%HOME%` key directory. On Linux an
  unset value counts as off, because a custom container has app storage off by default and the
  check cannot tell it from a built-in image.
- Not set elsewhere, or the `IDataProtectionProvider` is `EphemeralDataProtectionProvider`: a
  warning in Development; in other environments the start fails with an
  `OptionsValidationException`. `o.AllowUnpersistedDataProtectionKeys = true` turns the error
  into the warning, for a host that persists keys in a way the check cannot see (an IIS app pool
  with a loaded user profile, a mounted default key directory).

The check runs only when the host starts, not for an `admin-kit` command.

### Data Protection keys (opt-in)

By default, the host configures Data Protection key storage. With
`o.StoreDataProtectionKeysInAdminSchema()`, AdminKit keeps the key ring in
`admin.data_protection_keys` through its own `IXmlRepository` (no extra package).

Warning: these keys encrypt the admin cookie and the TOTP secrets in the same database. A copy of
the database then gives both the encrypted secrets and the keys. With this option, the host must
also protect the keys at rest with a key that is not in the database (for example
`ProtectKeysWithCertificate` or a key management service). AdminKit logs a warning on start when
the option is on and no key protection is configured (`KeyManagementOptions.XmlEncryptor` is
null after configuration). The repository is set in a post-configure step; when the host also
set a repository (`PersistKeysTo...`), the start fails instead of one of them being used
silently. The keys are read and written on a plain connection of the AdminKit data source,
outside any unit of work (Data Protection calls the repository synchronously). The table comes
with the migration `Admins`, so the migrations must run before the first request.

### Database providers

Decision: [ADR-0012](adr/0012-database-provider-packages.md). Plan: [database-providers](plans/database-providers.md).

The core has no database driver. `AdminKitDbContext` has the provider-neutral model; the options
carry an internal `AdminDbDialect`, which adds the settings of its database to the model and does
the work that LINQ cannot express. A provider package is a friend assembly of the core with the
same version (an exact NuGet dependency and a version check when the dialect is made).

| Dialect work | PostgreSQL | SQL Server 2019+, Azure SQL Database | SQLite |
|---|---|---|---|
| Row lock (`ForUpdate`: invitation and tokens by hash and purpose, roles, admin) | `FOR UPDATE` | `WITH (UPDLOCK, ROWLOCK)`, also with `READ_COMMITTED_SNAPSHOT` | a plain read: each unit of work starts with `BEGIN IMMEDIATE` and holds the write lock of the file |
| Migration lock (session) | `pg_advisory_lock` | `sp_getapplock`, owner `Session` | the EF Core migration lock |
| Grant and code role sync lock (transaction) | `pg_advisory_xact_lock` | `sp_getapplock`, owner `Transaction` | not needed |
| Audit retention: one instance | `pg_try_advisory_lock` | `sp_getapplock` with timeout 0 | none: batches wait for the write lock; each entry counts its own rows |
| Database time (audit time, retention cutoff) | `now()` (transaction start) | `SYSUTCDATETIME()` | `julianday('now')` as UTC microseconds |
| Audit cursor | row value `(occurred_at, id) < (@t, @id)` | `occurred_at < @t OR (occurred_at = @t AND id < @id)` | as SQL Server |
| Audit IP column and network filter | `inet`, `<<=` | `varbinary(16)`: IPv4 as `::ffff:a.b.c.d`, read back as IPv4; a network is a byte range (`BETWEEN`) | `BLOB`, as SQL Server |
| JSON columns | `jsonb` | `nvarchar(max)` with `ISJSON` | `TEXT` with `json_valid` |
| Times | `timestamptz` | `datetimeoffset(6)` | `INTEGER`, UTC microseconds since 1970 (value converter for columns and parameters) |
| Indexed strings and hashes | `text`, `bytea` | `nvarchar(256)` (e-mail), `nvarchar(200)` (names, keys), `varbinary(32)` (hashes) | `TEXT`, `BLOB` |
| Key strings (settings, permissions, kinds, audit values) | default collation (case-sensitive) | `Latin1_General_100_BIN2` | `BINARY` |
| `ck_audit_entries_action` | regular expression | `LIKE` with a binary collation (the writer checks the full rule) | `GLOB` |
| Tables | schema `admin` | schema `admin` | prefix `admin_`, no schema |
| History table | `admin.__migrations_history` | `admin.__migrations_history` | `admin_migrations_history` |

Errors (`AdminDbErrors`) are read without a driver reference, so they also work for a host entity
context on another provider: PostgreSQL `SqlState` (23505, 23503, 23001, 42501), SQL Server
`SqlException.Number` (2627 and 2601 unique; 547 foreign key or in use; 50001, 229 and 230 guard),
SQLite `SqliteExtendedErrorCode` (2067 and 1555 unique; 787 foreign key; 1811 guard, or in use for
an `ON DELETE RESTRICT` message).

Audit guard for each provider:

| Guarantee | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| No `UPDATE` | trigger | `INSTEAD OF UPDATE` trigger (`THROW 50001`) and `DENY UPDATE` | trigger (`RAISE(ABORT)`) |
| No `DELETE` of an entry newer than 90 days | trigger | `AFTER DELETE` trigger | trigger |
| No `TRUNCATE` | trigger | needs `ALTER`; the empty table `audit_truncate_guard` has a foreign key to `audit_entries`, so nobody can truncate it | no `TRUNCATE` in SQLite |
| No forged ID or time | trigger | `IDENTITY` (an explicit ID needs `ALTER`); an `AFTER INSERT` trigger refuses a time more than 5 seconds from the database time | not enforced |
| Who can switch the guard off | the owner, a superuser | a user with `ALTER`, `CONTROL` or `TAKE OWNERSHIP` on the table or the schema, `IMPERSONATE` on an owner, `db_owner`, `db_ddladmin`, `sysadmin` | every process that can write the file |

SQL Server grant (`--grant-to <user>`, `o.MigrationsGrantTo`): `GRANT SELECT, INSERT, UPDATE,
DELETE ON SCHEMA::admin`, then `DENY UPDATE` on `audit_entries`, `DENY` all on
`__migrations_history`, and `DENY INSERT, UPDATE, DELETE` on `audit_truncate_guard` (a row there
would make each retention `DELETE` fail; a 547 there counts as a guard error). Before the grant,
the check refuses the migration user, `dbo`, the schema owner, and a user that has (after
`EXECUTE AS USER`, so also through roles) `ALTER`, `CONTROL` or `TAKE OWNERSHIP` on
`admin.audit_entries` or schema `admin`, `IMPERSONATE` on the schema owner, the migration user or
`dbo`, `CONTROL`, `ALTER ANY SCHEMA`, `ALTER ANY ROLE` or `ALTER ANY USER` on the database, or
membership of `db_owner`, `db_ddladmin` or `db_securityadmin`. The start check reads the same
rights of the runtime user. On SQLite, `--grant-to` and `MigrationsGrantTo` are refused, and the
start check needs the table and its two guard triggers; it logs that the guard is not enforced.

Migrations: each provider package has its own set (`src/AdminKit.<Provider>/Migrations`).
`scripts/add-migration.sh <Name>` adds one migration for each provider. A model change without a
migration for each provider fails the unit tests.

### Subscriptions data (v0.2)

`AdminKit.StoreBilling` is the admin UI for `StoreBilling.Entitlements` (version range
`[0.3.0, 2.0.0)`, ADR-0008). Host guide: [store-billing.md](store-billing.md).

- **No tables, no migrations.** StoreBilling stores the catalog (product → entitlement → feature),
  the store grants and the manual grants in the host's own store (in memory, or in the host
  `DbContext` with `StoreBilling.Entitlements.EntityFrameworkCore`). AdminKit writes only audit
  entries.
- **Subject mapping.** `MapUserType(userType, subjectType)` maps an AdminKit user type to one
  StoreBilling subject type: `AdminUserRef(userType, userId)` →
  `EntitlementSubject(subjectType, userId)`. The subject ID is the AdminKit user ID; two user
  types cannot share a subject type.
- **Access rules stay in StoreBilling.** The tab shows `IEntitlementService.GetAccessAsync`, and
  the state of a row comes from the SDK model. Manual grants and store purchases are combined in
  the SDK.
- **One path to the SDK.** The internal `BillingService` checks the permission first, runs each
  SDK or dead-letter call in a child DI scope with `OperationTimeout`, and wraps every write in
  `IAdminAuditLog.WriteAroundAsync`.
- **Dead-letter contract.** StoreBilling keeps no notifications, so the host owns the inbox and
  its dead-letter queue. The optional read contract `IAdminBillingDeadLetterStore` (`ListAsync`
  with a store filter and paging; items without a payload member) is registered with
  `UseDeadLetters<TStore>()` and shown read-only on `/billing/dead-letters`.

### Files (v0.5)

`AdminKit.Files` is a module for static files (host guide: [files.md](files.md), plan:
[plans/files.md](plans/files.md), decision: [ADR-0013](adr/0013-files-module.md)). It references
`AdminKit` for the page shell and the audit service, and uses **no database**: no table, no
migration, no EF Core type.

- **Port.** `IAdminFileStore` (five members: list, create-only put, delete, create folder, delete
  empty folder). A store never overwrites a file and has no rename. `AdminFilePath` is the one
  validated path type; the service and every store check it. A store skips and counts a stored key
  that is not a valid path.
- **Stores.** The local file system store is in `AdminKit.Files`. Azure Blob and S3 stores come in
  their own packages (`AdminKit.Files.S3` uses `AWSSDK.S3`; create-only through `If-None-Match: *`). The public URL is `PublicBaseUrl` plus the path, built when it is read.
- **Upload pipeline.** Normalize the name, check the extension, copy the stream to a temp file
  (counting the real bytes), check the first bytes against the extension, then write create-only
  with a free name. The browser content type is never used. Types with active content (HTML, SVG,
  script) are never allowed.
- **Audit.** `IAdminAuditLog.WriteAroundAsync` (the store call is outside the AdminKit
  transaction): `files.upload`, `files.delete`, `files.folder.create`, `files.folder.delete`.
- **Permissions.** `files.view`, `files.upload`, `files.delete`; every service method checks its
  permission first.
- **CSP.** `IAdminModuleBuilder.AddImageSource(origin)` adds an origin (scheme, host, port only) to
  `img-src` of the admin pages, so the preview can load the public URL.

### Feature flags (v0.5)

`AdminKit.FeatureFlags` lets admins change values that the host declares in code (decision:
[ADR-0014](adr/0014-feature-flags-module.md), plan: [plans/feature-flags.md](plans/feature-flags.md)).
The package has the data, the runtime, the page, the value types (bool, string, integer, number,
JSON), dynamic keys and the client endpoint. Host guide: [feature-flags.md](feature-flags.md).

- **Friend assembly.** The package uses the table, the unit of work and the locks of the core, so it
  has the same version as the core (an exact dependency, as the provider packages).
- **Whitelist.** Only declared keys change. The configuration source holds declared keys only, so a
  row written to the table directly cannot set another key. A row with another type, or a value that
  fails a declared check, is ignored.
- **Reload.** `FlagsPoller` (a hosted lifecycle service) reads the table on start and every
  `ReloadInterval` (default 30 s) with one budget of 5 s for the pool wait, the open and the query.
  It raises the reload token only on a change and keeps the last data on an error. A change applies
  in every process within the interval plus the budget, and at once in the process of the admin.
- **Writes.** Permission, value checks, a fresh read of the table, options validation
  (`AddLiveOptions<T>(section)`) and rules on that state, then one unit of work: the transaction
  lock `AdminLock.FeatureFlags`, a check that no row version changed since the fresh read (else a
  conflict), the row, and the audit entry (`flags.set`, `flags.reset`, target `feature_flag`).
- **Value types.** `AddFlag`, `AddString`, `AddInteger` (`long`), `AddNumber` (`decimal`) and `AddJson`.
  A value is stored as canonical text and has the same checks in every path: the dialog, the service
  and the poller. A string has `MaxLength` and an optional `Pattern` (100 ms timeout); an integer or a
  number has `Min` and `Max`; JSON is one text at the key (not split into child keys), at most 32 levels
  deep, with `MaxBytes` and an optional `Validate`. No value is larger than 16 KB.
- **Dynamic keys.** `AllowDynamicKeys` (off by default) lets an admin with `flags.manage` make, change
  the schema of, and delete typed keys under one prefix (default `RemoteConfig`, 200 keys, 1 MB). A
  dynamic key is stored as a row of kind `dynamic` with its schema as JSON (`value_schema`). It never
  shadows a declared key or a configuration value: the start refuses a prefix that touches a declared
  key, a create refuses a key that a configuration provider already uses (or a parent or a child of
  it), and the poller ignores a dynamic row that is outside the prefix or that the configuration now
  shadows. There is no rename. `DynamicKeysService` makes the three operations (`flags.create`,
  `flags.schema`, `flags.delete`); setting the value is `flags.set` as for a declared key.
- **Client endpoint.** `MapAdminKitRemoteConfig(pattern)` maps `GET` and gives the declared keys marked
  `Public` and the dynamic keys with the public switch, by full key, as `{ "values": { ... } }`. It
  needs authorization by default (`RequireAuthorization()`); the host opts out with `AllowAnonymous()`
  or sets its own policy and rate limit. The response has an `ETag` (SHA-256 of the body), answers
  `If-None-Match` with 304 and has `Cache-Control: no-cache`. It gives no description, source, admin
  or time. This is the one exception to the rule that a client endpoint returns data of the current
  app user only: remote config is the same for every caller, and the host marks each key public.
- **Permissions.** `flags.view` (Admin) and `flags.manage` (sensitive, no built-in role).
- **Worker.** `AddAdminKitFeatureFlagReader` registers the data access, the source and the poller
  only (no admin, no writes).

## Permissions

One naming scheme for every module: lowercase segments with dots, `<module>[.<scope>].<action>`.

- The first segment is the module ID. The last segment is the action (`read`, `grant`,
  `reset_password`). A middle segment is used only when the module has more than one scope of the
  same action, for example one per user type.
- Examples: `audit.read`, `system.health`, `admins.manage`, `roles.manage`, `settings.manage`, `billing.read`,
  `billing.grant`, `billing.catalog`, `users.customer.read`, `users.customer.reset_password`.
- `users.read` in issue #5 becomes `users.<type>.read`, because #8 sets permissions per user type.
- Permission names are public API (ADR-0005).
- Rule: `^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*){1,2}$`, at most 100 characters, first segment equal
  to the module ID. A bad name, a duplicate, an empty description or a bad page rule stops the
  start (`OptionsValidationException` with every problem).
- SuperAdmin has every registered permission. Admin and Manager get the permissions whose
  module grants them to that role. A SuperAdmin-only permission (`roles.manage`,
  `admins.manage`, `settings.manage`, internal flag) is never in a custom or code role.
- A sensitive permission also needs a session with `mfa` in `amr`.

### Code roles

`o.AddRole("Support", "users.customer.read", ...)` declares a role in code. The start fails when
its name is empty, has leading or trailing white space, is longer than 64 characters, is a
built-in role name (any case) or is declared twice (any case), or when a permission is not
registered or is SuperAdmin only.

The sync makes the `code` rows of `roles` equal to the code. It runs after `admin-kit migrate`,
after `ApplyMigrationsOnStart` (a failure stops the start), or else once per process at the first
permission check (a failure is logged; a running sync is shared, a check waits for it at most
2 seconds, and after a failure no check tries again for 10 seconds). One sync is one
transaction under `pg_advisory_xact_lock` with a fixed key, actor `system:role-sync`. It always
opens its own unit of work, also when a check inside another unit starts it. Until a sync of the
process works, code roles give no permissions (fail closed); built-in and custom roles do.

| Case | Result |
|---|---|
| No role with the name | Insert (`kind = code`) with its permissions |
| `code` row, other permissions or another name case | Set them; `version + 1` |
| `code` row, same permissions | Nothing |
| `code` row with `code_removed_at`, in code again | Clear `code_removed_at`; set the permissions |
| `custom` row with the same name | Not applied; error in the log on every sync; the custom role does not change |
| `code` row no longer in code | Delete its permissions, set `code_removed_at`; assignments stay |

Rolling deploys: a sync that writes records the start time of its process in `code_role_sync`. A
sync from a process that started before that time writes nothing; it uses the stored roles and
logs a warning when its own set is different. So an old instance that is still running cannot set
its old roles again after `admin-kit migrate` of the new version, also at its first check. An old
instance that is started or restarted after the new ones still can: do not restart old instances
during a deploy. The start times come from the clock of each host.

### Role management

Two internal services do every role write; the roles pages (and #4's admin pages) only call them.
`IAdminRoleService` creates, edits, deletes and converts roles; `IAdminRoleAssignmentService`
sets the roles of an admin and gives #4 the invitation and last-SuperAdmin checks. Every method
runs in `IAdminUnitOfWork.ExecuteAsync` (it joins the caller's unit). Every caller set and target
set below is read from the database in that transaction, never from the cache.

| # | Rule | Applies to |
|---|---|---|
| E1 | Caller has `roles.manage` (roles) or `admins.manage` (assignment), both sensitive, so with an MFA session | Every method, reads too |
| E2 | `built_in` and `code` roles are not edited or deleted, by any caller. A code role removed from code can be deleted or converted to custom | Update, delete |
| E3 | Every permission of the new set is registered and not SuperAdmin only | Create, update |
| E4 | The new set is a subset of the caller's set | Create, update |
| E5 | The current set of the role is a subset of the caller's set | Update, delete, convert |
| E6 | Every role added or removed gives a subset of the caller's set | Assignment, invitation |
| E7 | The target admin's set is a subset of the caller's set | Assignment |
| E8 | Only an active SuperAdmin adds or removes the SuperAdmin role | Assignment, invitation |
| E9 | At least one active admin keeps the SuperAdmin role | Assignment, #4 deactivate and delete |
| E10 | A role with assigned admins is not deleted; the error has their number | Delete |
| E11 | Name trimmed, 1 to 64 characters, unique without case, not a built-in name and not the name of a code role declared in the process (also before its first sync) | Create, update |

- A denied caller gets `AdminForbiddenException` (E1, E4 to E8; logged as a warning with the
  rule). A validation or conflict error is the internal `AdminRoleException` with an error code
  (E2, E3, E9, E10, E11, not found, stale `version`). Nothing is written in either case.
- E9: every change that can remove a SuperAdmin first locks the SuperAdmin row of `roles`
  (`SELECT ... FOR UPDATE`), then counts the active SuperAdmins. `SetRolesAsync` always takes this
  lock first, so assignment changes run one at a time and read every earlier commit.
  `EnsureNotLastSuperAdminAsync` throws `InvalidOperationException` outside a unit of work.
- Lock order: the SuperAdmin row of `roles` first, then the `admins` row. `SetRolesAsync` locks
  the SuperAdmin row and then writes the target's stamp. So a deactivate or delete (#4) calls
  `EnsureNotLastSuperAdminAsync` before it writes the admin row in its unit; the other order can
  deadlock with a parallel assignment change.
- Convert to custom is refused (`NameReserved`) when the process declares the role name in code
  again but has not synced it yet.
- Delete locks the role row before it counts the assignments (E10).
- An assignment change renews the admin's security stamp in the same transaction (ADR-0004):
  the admin signs in again. A role permission edit does not: the sets are read live.
- After the commit, the cache is cleared and the internal notification `AdminPermissionsChanged`
  runs with `AdminRoleChanged(RoleId, RoleName, Action)` or `AdminRolesAssigned(AdminId, Added,
  Removed)`. A rollback drops both.
- Invitations (#4): `EnsureCanAssignAsync` at create (the caller), and
  `EnsureInviterCanAssignAsync` at accept: the inviter's current set must hold `admins.manage`
  and pass E6 and E8. No MFA check at accept.

Pages (`AdminKit` assembly, menu group "Administration"; all `[AdminPermission("roles.manage")]`):

| Route | Content |
|---|---|
| `/roles` | Every role with its source (built in, defined in code, custom), the number of permissions and admins; warnings for a custom role that blocks a code role and for code roles removed from code |
| `/roles/new` | Name, description and the permission picker |
| `/roles/{id}` | Custom role: edit, delete with a confirmation. Built-in and code role: read-only with the source. Code role removed from code: delete or convert to custom |

- The permission picker is grouped by module, with the description and a sensitive mark. It lists
  only the permissions that `IAdminRoleService.GetGrantablePermissionsAsync` returns: registered,
  not SuperAdmin only and in the caller's set (E3, E4). A custom role that gives a permission
  outside that list opens read-only with a note (E5 refuses its save and delete). Stored
  permissions that give nothing (not registered, or SuperAdmin only) show in a note; a save
  removes them.
- The role picker (internal `AdminRolePicker`, placed by #4 on the admin and invitation pages)
  reads `IAdminRoleAssignmentService.ListAssignableAsync` and disables every role that the caller
  may not add or remove (E6, E8), also a selected one.
- Every `AdminRoleError` has a text `RoleError<Code>` in `AdminKitStrings.resx`. An
  `AdminForbiddenException` from a page action is not caught by the page: the layout's error
  boundary shows it (below).
- The pages are convenience only: every write checks every rule again in the service.

Live changes in an open circuit:

- `AdminRouteView`, `AdminNavMenu` and `AdminAuthorizeView` subscribe to
  `AdminPermissionsChanged`. The route view checks the shown page again and shows the
  access-denied content when it is no longer allowed (an allowed page is not rendered again); the
  menu filters again; `AdminAuthorizeView` checks again.
- A denied action (`AdminForbiddenException` in a page) reaches the layout's error boundary: it
  shows a message, keeps the circuit and asks the route view (scoped `AdminPageCheck`) to check
  the page again from the database (in a unit of work, not the cache), so a revoke on another
  instance also closes the page. `MfaRequired` sends the browser to the step-up page
  (`/step-up?ReturnUrl=<this page>`, full load); so do the route view and the cookie handler for a
  page that needs only an MFA session.

Audit actions, through the internal hook `IAdminRoleAuditHook` in the same unit of work (written
to `audit_entries`; target `role` with the role ID, or `admin` with the admin ID for an
assignment): `roles.create`, `roles.update`, `roles.delete`,
`roles.convert` (before and after = name, description, kind, sorted permissions),
`admins.roles.assign` (before and after = `{"Roles": [sorted role names]}`) and `roles.sync` (actor
`system:role-sync`; insert, change, mark removed).

## Module API

Every module, built-in or not, uses this API. The roles, admins, settings and audit features
are built-in modules today; users joins with #8. Plan:
[plans/modules.md](plans/modules.md). PR 1 of #7 ships modules, permissions, pages and menu;
PR 2 ships user tabs and dashboard widgets; PR 3 ships actions on app users.

```csharp
public interface IAdminModule
{
    string Id { get; }            // ^[a-z][a-z0-9_]*$, at most 50 characters, unique
    string DisplayName { get; }   // key of the module strings, or plain text
    void Configure(IAdminModuleBuilder builder);   // called once, in AddModule
}

public interface IAdminModuleBuilder   // implemented by AdminKit only; new members are no break
{
    string ModuleId { get; }
    IServiceCollection Services { get; }

    IAdminModuleBuilder UseStrings<TResources>();   // titles and descriptions are resource keys
    IAdminModuleBuilder AddPermission(string name, string description,
        AdminBuiltInRoles grantTo, bool sensitive = false);   // no default for grantTo
    IAdminModuleBuilder AddPages(Assembly assembly);
    IAdminModuleBuilder AddMenuGroup(string id, string title, string? icon = null, int order = 0);
    IAdminModuleBuilder AddMenuItem<TPage>(string title, string? group = null, string? icon = null,
        int order = 0) where TPage : IComponent;   // link and permission come from the page

    IAdminModuleBuilder AddUserTab<TComponent>(string title, string permission,
        string? userType = null, int order = 0) where TComponent : IComponent;   // [Parameter] AdminUserRef User
    IAdminModuleBuilder AddDashboardWidget<TComponent>(string title, string permission,
        int order = 0) where TComponent : IComponent;
    IAdminModuleBuilder AddKeyedDashboardWidget<TComponent>(string key, string title, string permission,
        int order = 0, AdminWidgetWidth width = AdminWidgetWidth.TwoThirds) where TComponent : IComponent;   // ID <module>.<key>

    IAdminModuleBuilder AddAction<TTarget>(AdminActionDefinition<TTarget> action)
        where TTarget : notnull;   // TTarget = AdminUserRef or AdminEntityRef (V14)
}

public sealed record AdminUserRef(string UserType, string UserId);   // an app user (#8)
public sealed record AdminEntityRef(string EntityKey, string Id);    // a row of a host entity (#14)

[Flags] public enum AdminActionScope { Row = 1, Bulk = 2, RowAndBulk = Row | Bulk }

public sealed class AdminActionDefinition<TTarget> where TTarget : notnull   // init properties
{
    public required string Id { get; init; }           // <module id>.[<scope>.]<verb>; also the audit action
    public required string Title { get; init; }
    public required string Permission { get; init; }
    public required Func<AdminActionContext<TTarget>, CancellationToken, Task<AdminActionResult>>
        RunAsync { get; init; }
    public AdminActionScope Scope { get; init; } = AdminActionScope.Row;
    public bool RequiresConfirmation { get; init; }    // UI step only
    public bool RequiresReason { get; init; }          // 1 to 1,000 characters after trimming
    public string? UserType { get; init; }             // null = every user type
    public int Order { get; init; }
}

public sealed class AdminActionContext<TTarget>       // created by the runner only
{
    public TTarget Target { get; }
    public string? Reason { get; }                     // trimmed; null when empty
    public AdminActor Actor { get; }
    public IServiceProvider Services { get; }          // the circuit or request scope
}

public sealed class AdminActionResult
{
    public bool Succeeded { get; }
    public string? Message { get; }                    // module strings key or text
    public object? After { get; }                      // to the result audit entry, redacted
    public static AdminActionResult Success(object? after = null, string? message = null);
    public static AdminActionResult Failure(string message, object? after = null);
}

public sealed class AdminKitBuilder   // returned by AddAdminKit
{
    public IServiceCollection Services { get; }
    public AdminKitBuilder AddModule<TModule>() where TModule : class, IAdminModule, new();
    public AdminKitBuilder AddModule(IAdminModule module);
}
```

- **Registration.** `AddAdminKit` registers the core and the built-in modules (`roles`,
  `admins`, `settings`, `audit`, `users`, `entities`, `system`, in this order) and returns `AdminKitBuilder`. `AddModule` creates the
  module and calls `Configure` at once, exactly one time, so the module adds its services before
  the container is built. Host modules follow in call order. A package extends the builder
  (`builder.AddBilling(...)`), as authentication handlers extend `AuthenticationBuilder`.
  The options have no module member.
- **Errors.** An exception from `Configure` stops `AddModule` (`InvalidOperationException` with
  the module ID and type; the original is the inner exception). A builder used after `Configure`
  returned throws. `AddModule` after the container is built throws. Every other rule is checked
  on start (below).
- **Catalog.** The definitions go to an internal frozen catalog. The permission registry, the
  router, `MapRazorComponents` and the menu read it. Nothing is added at run time.
- **Built-in modules** use the same builder. Their only internal extras: their pages are in the
  always-scanned `AdminKit` assembly, and they can mark a permission SuperAdmin only.
- **Menu.** The dashboard is a built-in top-level entry. AdminKit registers the core group
  `admin` (Administration); the built-in roles, admins and audit pages join it. An item shows
  only when the evaluator allows its page; a group without visible items is hidden. Order:
  top-level items first, then groups by order, title key and module order; inside a group by
  order, title key and module order. Icons are SVG strings from code (no MudBlazor type in a
  signature).
- **User tabs and dashboard widgets.** A tab or widget shows only when the evaluator allows its
  permission (`HasPermissionAsync`, before the component is created); without it the part is not
  rendered at all. A tab also needs its `userType` to be null or the user's type. Order: order,
  title key, module order. The internal tab host (`AdminUserTabs`, placed by the #8 user detail
  page) creates only the selected tab's component. Each part renders in its own error boundary:
  an exception is logged with the module ID and the part shows a general error text; the page,
  the other parts and the circuit stay. An `AdminForbiddenException` is a denial: the part shows
  the access text of its reason (a step-up link for `MfaRequired`, no redirect) and only a debug
  line is logged. A widget has the ID `<module id>.<position>` (no type name in the markup). Both filter again after a committed role change. The
  check is a convenience for the render: a part's services check the permission for their data
  (risk R1 of the plan).
- **Actions.** The internal action bar (`AdminActionBar`, placed by the #8 user pages with one
  target for a row or the selection for bulk) shows the actions of its scope whose user type fits
  every target and whose permission the admin has, in order (order, title key, module order). A
  click asks for the confirmation and the reason when the action needs them. The internal,
  scoped action runner is the control; it never trusts the bar. Per run: (1) find the action by
  ID; (2) a bulk run of more than 100 targets is refused before any run, with a message that names
  the limit; (3) the scope again: a row-only action is refused in a bulk run, a bulk-only action in
  a single run; (4) the reason: trimmed, at most 1,000 characters (never cut), required when
  `RequiresReason`. Then per target, in order: (5) the target (user type of the action, a valid
  user type and ID); (6) `EnsurePermissionAsync` in a short unit of work, so the check reads the
  database and not the cache, and a revoke during a bulk run denies the next targets; (7) the
  result-aware `IAdminAuditLog.WriteAroundAsync` around `RunAsync`, outside any AdminKit
  transaction: `attempted`, then `succeeded` or `failed` from the result (action = action ID,
  target type = user type, target ID = user ID, the reason, `after` from the result; a failure
  message is the reason of the failed entry). A refusal writes nothing. An
  `AdminForbiddenException` runs nothing and writes nothing; the bar shows the access text (a
  step-up link for `MfaRequired`, no redirect, as in a slot). An exception is audited as
  `failed`, logged with the module ID, and the bar shows a general text. A failed or refused
  target does not stop a bulk run; a cancel (closed circuit) stops after the current target.
  The bar shows the result, or for bulk a summary (done, failed, not allowed) with the first
  failure texts. There is no action mode inside `IAdminUnitOfWork` (Q9) and no "before"
  snapshot: `WriteAroundAsync` writes `before` from the entry, before the call.
- **Reserved IDs.** A host module cannot use these as its module ID or menu group ID: the
  built-in module IDs (`roles`, `admins`, `settings`, `audit`, `users`), the core group `admin`,
  the audit prefixes `auth` and `setup`, and the first route segment of every `AdminKit` page that
  the ID rule can match (`login`, `logout`, `invite`, `profile`, `dashboard`), and the module IDs of the optional packages
  (`files`, `flags`, `billing`). A package module is exempt when the assembly of its type is that
  package (simple name and public key token); a host cannot set this. A unit test
  compares the list with the `AdminKit` routes. The prefix `adminkit` (`adminkit` or
  `adminkit_*`) is reserved for built-in modules of later versions. The list is fixed in 1.0.0
  (ADR-0020); see [modules.md](modules.md#reserved-ids).
- **No overrides.** A module cannot replace a definition of another module: the same route,
  permission or group ID is a start error, never "last wins". A module may use a permission or a
  menu group of another registered module by name.
- **Not in 0.1** (no user yet, ADR-0006): admin endpoints (`MapAdminEndpoints`; first user is an
  export), the public event bus (`IAdminEvent`, `IAdminEventBus`, `AddEventHandler`; follow-up
  #38), actions on host entities (#14), a public action runner (#14), action inputs other than the
  reason (a module dialog that calls a checked service instead) and an action mode inside
  `IAdminUnitOfWork`.

### Pages and routes

There is one route table: the Blazor router. `AddPages(assembly)` adds the assembly to the
router (`AdditionalAssemblies`) and to `MapRazorComponents`; no other path adds a routable admin
page. Routes are relative to the admin prefix (`@page "/billing/grants"` is
`/admin/billing/grants`). Every route of a module page is `/<module id>` or starts with
`/<module id>/`, so a module cannot take a built-in route or the route of another module.

A page assembly must hold admin pages only. The Blazor router adds every routable component of an
assembly and cannot filter by type or namespace, so `AddPages` on an assembly with other Blazor
pages would make those pages routable under the admin prefix too. So:

- Module pages live in their own Razor Class Library (for example `MyApp.Admin`). A host module
  without pages can stay in the host assembly, because components that are not routable are
  rendered by type and are not scanned.
- `AddPages` rejects the `AdminKit` assembly and the host application assembly
  (`IHostEnvironment.ApplicationName`).
- The sample host (#10) keeps its custom module with pages in a separate project.

The permission of a page has one place: `[AdminPermission("...")]` on the component. On start,
AdminKit scans every page assembly. It fails the start when a routable component has no
`[AdminPermission]`; `[AdminAnyAdmin]` and `[AllowAnonymous]` are allowed on `AdminKit` pages
only. The error lists the full type name and the route of every rejected component.
So a module page cannot be reachable without a check. The router's
authorization check covers interactive navigation; the endpoint check covers the first request.

### Start checks

Every module problem goes into one `OptionsValidationException`, with the module ID and type in
each line, together with the permission and page errors:

| # | Check |
|---|---|
| V1 | Module ID matches `^[a-z][a-z0-9_]*$`, at most 50 characters |
| V2 | Module IDs are unique (also the same type twice) |
| V3 | `DisplayName` is not empty |
| V4 | A host module ID or menu group ID is not a reserved ID or in the prefix `adminkit` |
| V5 | `AddPages` is not called with the `AdminKit` assembly or the host application assembly |
| V6 | A page assembly is added once |
| V7 | A page assembly has a routable component |
| V8 | Every module route is `/<module id>` or under `/<module id>/` |
| V9 | No two admin pages (the `AdminKit` pages included) have the same route after normalization (case, parameter names and constraints) |
| V10 | No route under `_blazor`, `_framework`, `_content` or the keep-alive path |
| V11 | A menu item page is a routable page of the module with a route without parameters, once in the menu |
| V12 | A menu group ID is `<module id>` or `<module id>.<name>` and unique; an item names a registered group |
| V13 | An action ID is `<module id>.[<scope>.]<verb>` (2 to 4 segments, at most 100 characters, the first segment the module ID) and unique; the title is not empty; `RunAsync` is set; the scope has `Row` or `Bulk` and nothing else |
| V14 | The action target type is `AdminUserRef` (no `EntityKey`) or `AdminEntityRef` (with `EntityKey`, no `UserType`) |
| V15 | The permission of an action, tab or widget is registered (by any module) |
| V16 | A tab or widget component is not abstract, not routable and registered once per slot (a tab once per user type; a tab for every user type is its only registration); a tab has a public `[Parameter] AdminUserRef User`; the title is not empty |
| V17 | A tab or action `userType` is null or matches `^[a-z][a-z0-9_]*$` (#8 adds "is a registered user type") |
| V18 | Page attributes and permissions (permission registry and page scanner) |
| V19 | `IAdminAuthorization`, `IAdminAuditLog` and `IAdminContext` are the AdminKit types and the `AdminKit` policy is unchanged (checked by the start service, because it resolves services) |

### Caches

| Cache | Holds | Where | Time |
|---|---|---|---|
| Permission cache (`AdminPermissionCache`) | the permission set of an admin | memory of the instance, always | 10 seconds |
| Session cache (`AdminSessionCache`) | whether a session is active | memory of the instance, always | 10 seconds |
| Widget cache (`AdminWidgetCache`) | the result of a dashboard query | memory, or the host's `IDistributedCache` | `Dashboard.CacheDuration` (1 to 5 minutes) |
| Admin name cache (`AdminActorNameCache`) | the display name of an admin account | memory (at most 1,000), or the host's `IDistributedCache` | 60 seconds |

The permission cache and the session cache are security state. They never move to a distributed
cache: a write reads the database in its own transaction, and a view is stale for at most 10 seconds,
so the staleness is bounded without a shared store. The widget cache and the name cache only affect
speed, so they can be shared.

The default is memory in each instance, with no behavior change. A host with many instances opts in
with `o.Cache.UseDistributedCache = true` and `o.Cache.KeyPrefix = "example-admin:"` (`AdminCacheOptions`):

- AdminKit uses `IDistributedCache`, not `HybridCache`. `IDistributedCache` is in the shared
  framework, so the package has no new dependency. `AdminWidgetCache` already runs one load for each
  key in a process, and a name needs no second memory layer, so `HybridCache` would add a package for a
  feature that is already there.
- The host registers the implementation (for example `AddStackExchangeRedisCache`). Without one, the
  start fails with a message (`UseDistributedCache` without `IDistributedCache`). A missing or
  invalid `KeyPrefix` fails the options check.
- Every key has `KeyPrefix` in front of it (`adminkit.widget:<widget>:<key>`, `adminkit:actor:admin:<id>`).
  Two hosts that share one Redis use different prefixes.
- Values are plain JSON (System.Text.Json) in a small envelope. A widget result type must round-trip
  exactly: records and plain classes with simple members; no `object` or polymorphic members (they read
  back as `JsonElement`) and no live objects such as a `DbContext` or a stream. A type that does not
  serialize or read back is logged once and then kept in memory for the life of the process (the
  widget never fails). A read that takes longer than 250 ms is a miss.
- The built-in "latest users" widget (`AdminUserSummary` rows with `object` field values, email and
  display name) is not shared: it stays in memory with the option on. The other built-in results
  (counts, the health snapshot, the billing statistics, admin names) are covered by round-trip tests.
  The cached values are not encrypted, so the host protects its store like the database.
- The "permission before the cache, no admin in the key" rule holds across instances: a shared result is
  served to an admin on any instance.
- An eviction after the commit of a rename or a deactivation removes the key from the distributed cache,
  so every instance sees the change at once, not after 60 seconds.
- A distributed cache that fails never fails a page: a read that fails is a miss, a write or a removal
  that fails is logged as a warning. After a failed removal, other instances keep the old name until the
  60-second time ends.

### Cross-cutting services

```csharp
public interface IAdminAuthorization
{
    // For IAdminContext.Actor. A sensitive permission also needs IAdminContext.IsMfaSession.
    Task<bool> HasPermissionAsync(string permission, CancellationToken ct = default);
    Task EnsurePermissionAsync(string permission, CancellationToken ct = default); // throws AdminForbiddenException
}

public interface IAdminUnitOfWork
{
    // One connection and one transaction for every AdminKit DbContext in the scope.
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default);
}

public interface IAdminAuditLog
{
    // Actor, IP and correlation ID come from IAdminContext; the time from the database. Joins the
    // current unit of work; throws outside one.
    Task WriteAsync(AdminAuditEntry entry, CancellationToken ct = default);

    // A call outside the transaction: attempted entry, the call, result entry (attempt_id).
    // Throws inside a unit. A return is succeeded; an exception or a cancel is failed.
    Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation,
        CancellationToken ct);

    // The same; the mapper decides the outcome, after and reason from the returned value.
    Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation,
        Func<T, AdminAuditResult> result, CancellationToken ct = default);
}

public sealed class AdminAuditResult
{
    public static AdminAuditResult Succeeded(object? after = null, string? reason = null);
    public static AdminAuditResult Failed(string? reason = null, object? after = null);
    public AdminAuditOutcome Outcome { get; }
    public object? After { get; }
    public string? Reason { get; }
}

public sealed record AdminAuditEntry(string Action, string TargetType, string? TargetId,
    object? Before = null, object? After = null, string? Reason = null)
{
    public AdminAuditOutcome Outcome { get; init; } = AdminAuditOutcome.Succeeded;
}

public enum AdminAuditOutcome { Succeeded = 0, Failed = 1, Attempted = 2 }

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class AdminAuditRedactAttribute : Attribute;
```

The host registers modules on the builder that `AddAdminKit` returns:
`AddAdminKit(...).AddModule<SupportModule>()`. Packages add an extension method to the builder:
`builder.AddBilling(b => ...)`. The public event bus is not in 0.1 (follow-up #38); the
internal after-commit callback stays.

### Later: client endpoints and segments

No 0.1 module uses client endpoints (endpoints for app clients, outside the admin) or user
segments. Their first user is #15. They are not in the 0.1 API. When they come, with the durable
outbox:

- Exception: the remote config endpoint of the feature flags (`MapAdminKitRemoteConfig`) gives the
  same values to every caller, only for keys that the host marked public. It needs authorization by
  default, as every client endpoint does.
- `MapAdminKitClientEndpoints(prefix)` requires authorization by default (the host's default
  policy, or a policy name in the options). The host opts out explicitly with
  `AllowAnonymous()`. A client endpoint returns only data for the current app user, never admin
  data.
- Segments are saved rules over user attributes that a store declares per user type.

### App users

The host implements one store per user type (ADR-0007). The admin never sees passwords or
tokens. The host creates and sends every confirmation and reset message.

```csharp
public interface IAdminUserStore                       // required
{
    Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken ct);
    Task<AdminUserDetails?> FindAsync(string userId, CancellationToken ct);
}

// Optional capability interfaces (each extends IAdminUserStore):
// IAdminUserProfileStore.UpdateProfileAsync(AdminUserProfileChange, ct)
// IAdminUserEmailStore.RequestEmailChangeAsync(AdminUserEmailChange, ct)
// IAdminUserPasswordStore.SendPasswordResetAsync(AdminUserPasswordReset, ct)
// IAdminUserBlockStore.SetBlockedAsync(AdminUserBlockChange, ct)      -> AdminUserResult
```

The host registers a store on the builder:

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(cs))
    .AddUserStore<CustomerStore>("customer", t =>
    {
        t.DisplayName = "Customers";
        t.Fields.Add(new AdminUserField { Key = "plan", Label = "Plan", Kind = AdminUserFieldKind.Choice,
            ShowInList = true, Filterable = true, Choices = [new("free", "Free"), new("pro", "Pro")] });
    })
    .AddUserStore<PartnerStore>("partner", t => t.DisplayName = "Partners");
```

- The built-in `users` module is configured inside `AddAdminKit` with no user type. Each
  `AddUserStore` call adds to it at once: the permission `users.<key>.read` and one permission
  per capability, the actions of the capabilities, the menu group Users (first type) and a menu
  link `users/<key>` that shows with `users.<key>.read`. The store is a keyed scoped `IAdminUserStore`; AdminKit never resolves
  it unkeyed. A call after the container is built throws.
- The capabilities are the capability interfaces of the store type.
  `AdminUserTypeOptions.Capabilities` can turn one off; a flag that the type does not implement
  stops the start.
- Permissions per type: `users.<key>.read` (Admin and Manager), `.edit` (Admin), and the
  sensitive `.change_email`, `.reset_password` and `.block` (Admin, MFA session). Only the
  capabilities in use get a permission.
- Start checks (with the module checks, in one `OptionsValidationException`): the key rule
  (`^[a-z][a-z0-9_]*$`, 1 to 40 characters, unique, not an AdminKit audit target type), the
  display name, the capabilities, the field rules (key, label, kind, filter kinds, choices,
  `MaxLength`, `Pattern`, `Min` and `Max`) and `StoreTimeout` (1 second to 5 minutes). The user
  type of a module user tab or action must be a registered type.
- **Pages.** `/users/{type}` lists the users of a type; `/users/{type}/details?id=...` shows one
  user (#8 PR 2). The ID is in the query string because the router decodes a path segment two
  times: an ID with the text `%2F` would arrive as another ID (spike S2). The pages have the
  internal rule `AdminPageAccess.UserType`: the endpoint needs a signed-in admin, and the route
  view checks `users.<key>.<verb>` before the page renders. The key comes from the catalog
  (exact ordinal match of the route value), not from the route text. A type that is not
  registered (also another case, for example `Customer`) shows the not-found content. A check
  without route values denies.
- **List state.** The list is an `AdminDataTable` (ADR-0018): the table holds the sort, the page
  and the page size, and pages by number when the store gives a total and by a page cursor when it
  does not. The query string holds the status and the Boolean and Choice filters (`f.<key>`). The
  search text and the Text filters stay in component state: they can hold names and emails, and a
  GET of the page is in request logs. A change of a filter or of the search gives the table a new
  key, so it starts on page 1. The first page loads after the first render, so a prerender calls no
  store. A list that shows an action bar has a "select all on this page" box, a count and the bulk
  bar once a user is checked; dates show in the admin time zone (`AdminFormat`).
- **Store calls.** `AdminUserService` (internal) is the only path from the pages to a store. It
  checks the permission first, then calls the store in a new DI scope with the admin principal,
  the remote IP and the correlation ID of the circuit, and with a token linked to the caller's
  token and `StoreTimeout` (default 30 seconds). It stops waiting at the timeout also when the
  store ignores the token; the scope of that call is disposed when the call ends. A store
  exception is logged (user type, operation, user ID; never search text or field values) and
  the page shows a general error. Items without an ID or display name, and a repeated ID in a page, are skipped with a warning.
- **Detail page.** `/users/{type}/details?id=...` renders the header, the profile, the controls
  and the user tabs (`AdminUserTabs` with `AdminUserRef(type, id)`) only after `FindAsync` of that
  type's store returned the user; otherwise it shows "not found" and no tab gets the user. The
  "Edit" button needs `users.<key>.edit` and the capability; the "Change email" button needs the
  capability and `users.<key>.change_email`, and it shows also when only the MFA step is missing
  (the write then goes to the step-up page through the layout). The email change is an inline
  form on the page. The edit form uses text inputs (dates `yyyy-MM-dd`, times in UTC) and lists
  for Boolean and Choice fields; it sends only the changed fields.
- **Writes.** `AdminUserService.UpdateProfileAsync` and `RequestEmailChangeAsync` check the input
  first (field rules per kind, the email, the reason: invalid input is refused before any
  permission check, store call or audit entry), then `users.<key>.read` and the write permission
  in a short unit of work (the database path), then run in one child scope:
  `IAdminAuditLog.WriteAroundAsync` of that scope around a `FindAsync` guard and the store write.
  When the guard does not find the user, the write method is not called and the audit has
  `failed` / `not_found`. The result mapper writes `succeeded` with the `after` shape, or
  `failed` with `not_found`, `invalid (<declared field keys>)`, `conflict` or `rejected`. A store
  exception or a timeout is `failed` with the exception type name. Shapes: profile edit
  `{ "changed": [keys], "values": {key: value} }` (values only for `AuditValues` fields) before and
  after; email change after `{ "pendingConfirmation": true, "oldAddressNotified": bool }`. The
  audit never holds an email address or the store message.
- **Actions.** Per type, with the capability: `users.<key>.block` and `users.<key>.unblock`
  (permission `users.<key>.block`, row and bulk) and `users.<key>.reset_password` (permission
  `users.<key>.reset_password`, row only: a bulk reset sends many messages and looks like
  phishing to users). Each has `UserType = <key>`, a confirmation and a required reason. They run
  through the module action runner (permission per target on the database path, bulk limit 100,
  one attempted and one result entry per target); the action calls
  `AdminUserService.SetBlockedAsync` or `SendPasswordResetAsync`, which check `users.<key>.read`
  and the action permission again and call the store with the `FindAsync` guard in a child scope,
  without a second audit entry. The result entry has `after` `{ "blocked": bool }` for block and
  unblock, and the failure reason is the error code (`not_found`, `invalid`, `conflict`,
  `rejected`) or the store's exception type; the admin sees the store message or a general text,
  and the store message is never audited. A store result has no success message, so a block
  shows a general text. The list has a selection column and a bulk action bar, and a row action
  bar per user; the detail page has the row action bar under the header. Both show only the
  actions whose permission the admin has.
- **Type scope.** A store sees and changes only users of its own type. One store class that
  serves several keys reads its key with `[ServiceKey]` and filters by it.
- A `Url` field value renders as a link only for an absolute `http`, `https` or `mailto` URI.

`AdminKit.Identity` (#9) gives a ready store over `UserManager<TUser>` for any `TUser` that
derives from `IdentityUser<TKey>` (`AddIdentityUsers<TUser>(key, filter, configure)`). The filter
is required and the store applies it to every read and write; the filter must not read a member
that the store writes. It implements every capability: profile edit through one
`UpdateAsync`, change email and password reset through Identity tokens and host sender callbacks
(the token never leaves the store and the callback; a callback exception becomes
`AdminIdentityCallbackException` without its text), and block through lockout
(`LockoutEnd = MaxValue`) and a new security stamp. Its start checks read the Identity user
store, not `UserManager`, because the `UserManager` constructor builds the token providers and
Data Protection reads `AdminKitOptions` during their validation. Guide:
[identity.md](identity.md).

### Entities

The host registers its own EF Core entities in code (#14, ADR-0011, host guide
[entities.md](entities.md), plan [plans/entity-crud.md](plans/entity-crud.md)). PR 1 of #14 has the
reads: the registration, the start checks, the list and the detail page. PR 2 has the form, the
validation and the EF write path (create, update, delete, soft delete) with the audit. PR 3 has
the write handler `IAdminEntityHandler<TEntity>`, the reference field and the lat/lng inputs.
PR 4 has the actions on entity rows, the deleted rows with restore, and the CSV export.

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(cs))
    .AddEntity<ShopDbContext, Product>("product", e =>
    {
        e.DisplayName = "Products";
        e.Column(p => p.Name).Search().Sort();
        e.Column(p => p.Status).Filter();
        e.Field(p => p.PurchasePrice).Sensitive();
    });
```

- The built-in `entities` module is configured inside `AddAdminKit` with no entity. Each
  `AddEntity` call adds to it at once: one permission per enabled operation
  (`entities.<key>.read|create|update|delete|export`; default operations: `Read` only), the menu
  group Data (first entity without `MenuGroup`) and a menu link `entities/<key>` that shows with
  `entities.<key>.read`. A call after the container is built throws.
- **Definitions.** `AdminEntity` (internal) is a copy of the options with the typed runtime
  `AdminEntity<TContext, TEntity>`. The registered members are expressions over the entity: the
  allowlist of what AdminKit reads. `AdminEntityCatalog` (singleton, frozen with the module
  catalog) checks the rules without the EF model (E1 key and options, E7 menu group, E9 sensitive
  members) when it is built, and the rules against the EF model of each context (E2 context and
  key, E3 members and kinds, computed members with a sort, filter or search translate to SQL) in
  the options validation on start. Both go into the one `OptionsValidationException`. The model
  checks read `context.Model` and `ToQueryString()`; they make no database query.
- **Pages.** `/entities/{entity}` and `/entities/{entity}/details?id=...` have the internal rule
  `AdminPageAccess.Entity`: the route view checks `entities.<key>.read` with the key from the
  catalog (exact ordinal match). An unknown key (also another case) shows the not-found content.
  A check without route values denies.
- **Reads.** `AdminEntityService` (internal) is the only path from the pages to the host data.
  It checks the query (page, size, search length, filters and a sort on registered columns with
  values of their type) before the permission, then `entities.<key>.read`, then reads in a new DI
  scope with the admin context of the circuit, a token linked to the caller's token and
  `e.Timeout`. It stops waiting at the timeout also when the provider ignores the token. The
  context comes from the scope (`AddDbContext`, `AddDbContextPool`), else from
  `IDbContextFactory<TContext>`. The pipeline: `Set<TEntity>().AsNoTracking()` → host query
  filters (never ignored) → `e.Query` → search (`ILIKE` with `%`, `_` and `\` escaped, OR over the
  search columns) → filters → count (`AdminEntityCount.Exact`) → sort (+ the key as the last sort)
  → `Skip`/`Take(size + 1)` → a projection to an `object[]` of the key and the columns. Filter
  and search values are query parameters (a captured box), never SQL text.
- **Sensitive members.** Sensitivity belongs to the member key. The list projection puts no
  sensitive member in the SQL and shows `***`; the detail projection reads it only for an admin
  with `entities.<key>.update`. An internal overload `FindAsync(entity, id, AdminSensitiveRead)`
  takes `AsUi` (this rule, the other overload) or `Never` (every sensitive member is `***`; it
  still needs `.read` and hides the references the admin may not read, and it does not check
  `.update`), for the MCP tools of ADR-0024. A computed member that reads a sensitive member is sensitive.
  E9 rejects a search, filter or sort on a sensitive member and a title that reads one.
- **Detail page.** The title, the fields (the columns when there are no fields) and the
  read-only child tables. A child table reads `SelectMany` over the navigation of the one row in
  the base scope, ordered by the child key, at most 200 rows.
- **List state.** The query string holds the choice, Boolean, number and date filters
  (`f.<key>`, `f.<key>.min`, `f.<key>.max`), the sort and the page. The search text and the text
  and ID filters stay in component state. A value that does not parse for its column is not
  applied.
- **Form.** `/entities/{entity}/new` (`entities.<key>.create`) and
  `/entities/{entity}/edit?id=` (`entities.<key>.update`) render the internal-use component
  `EntityForm`: one input per field in registration order. A field without write access (no
  public setter, a computed field without `set`, a store-generated value, a concurrency token, a
  generated key) shows its value and is never sent; a key that the database does not generate is
  written on create only. The edit form sends only the changed fields and the concurrency token
  values that `FindAsync` loaded (`AdminEntityRecord.Version`).
- **Validation.** Step 1 parses the text for the kind of the field (JSON must parse, at most
  64 KB). Steps 2 to 4 (`AdminEntityValues.Check`): required (a rule, a non-nullable EF property,
  a value type), the EF max length and precision, the DataAnnotations of the property
  (`Validator.TryValidateValue`), the rules `Required`, `MaxLength`, `Range`, `Pattern` (whole
  text, one-second timeout). The form and the service both run them; a failure in the service
  returns `Invalid` before any permission check or audit entry. Step 5 runs in the write, after
  the setters: the `e.Validate` callbacks and `IValidatableObject` (audited as `invalid (<keys>)`).
- **Writes.** `AdminEntityService.CreateAsync`, `UpdateAsync` and `DeleteAsync` check the input
  (only writable field keys, values of the field type, the reason: optional for create and
  update, required for delete), then `entities.<key>.read` and the operation permission in a
  short unit of work (database path), then call the runtime in a new DI scope with the timeout.
  The runtime uses the host context, so its `SaveChanges` overrides and interceptors run.
- **Scope guard.** An update or a delete first loads the tracked row by key through the read
  pipeline base: host query filters → `e.Query` → not soft-deleted. A missing row gives
  `NotFound` (audited `not_found`) before any setter, `Remove` or save.
- **Concurrency.** For each concurrency token of the EF model (for example `xmin`), the update
  compares the loaded value with the current one and sets it as the original value, so the save
  checks it too. `DbUpdateConcurrencyException` gives `Conflict`. Without a token the last write
  wins.
- **Delete.** `Remove`, or with `e.SoftDelete(member)` the member gets the UTC time of now (from
  `TimeProvider`; no kind for `timestamp without time zone`) or true. The soft-delete filter is
  part of the read pipeline base, so the list, the detail page and every write skip a deleted
  row. A foreign key or restrict violation (`23503`, `23001`) gives `InUse`; a unique violation
  (`23505`) gives `Duplicate`.
- **Audit.** Every write runs in `IAdminAuditLog.WriteAroundAsync` (the host context is not in
  the AdminKit transaction): action `entities.<key>.create|update|delete`, target type
  `entities.<key>`. `before` and `after` are `{ "changed": [keys] }`; a field with
  `.AuditValues()` (never a sensitive member, E9) also stores `values`. A delete stores
  `{ "title": ... }` only. A create has no target ID in the attempted entry; the result entry gets
  the new key through `AdminAuditResult.Created`. Form messages and values of other fields are
  never audited.
- **Write handler.** `e.UseHandler<THandler>()` registers `THandler` as a keyed scoped
  `IAdminEntityHandler<TEntity>` (key: the entity key; E8 checks the registration and a write
  operation). With a handler the runtime never writes through the context: after the same input
  and permission checks, it runs the scope guard as an untracked read (a missing row: `NotFound`,
  no handler call), reads the `before` values from that row, calls the handler inside
  `WriteAroundAsync` with an `AdminEntityChange<TEntity>` (ID, validated values, concurrency
  token values, reason, `ApplyTo` over the registered setters), and after a success reads the row
  again (untracked) for the `after` values. `AdminEntityResult` maps to the write result
  (`Rejected` is audited `rejected`; its message shows on the form and is not audited). A failure
  of the read after a success (own 5-second limit, not the call token) gives the keys-only shape
  with `"after_values": "unavailable"`, never a failed write. With a handler, a member field
  without a public setter is writable only with `.Editable()` (the handler reads `Values`), and
  `Create` needs no parameterless constructor. Step 5 of the validation is for the EF path only.
- **References.** `Field(p => p.ForeignKey).Reference<TTarget>(display, search)` keeps the kind
  of the key (Id, Number or Text) and adds an `AdminEntityReference` to the member; a column with
  the same key shares it. E5 checks that the member is a single-column foreign key to `TTarget`
  in the model (the principal key gives the lookup property) and that the expressions translate.
  The list and the detail page replace each key with `AdminEntityDisplay(key, text)` after the
  page query: one untracked `WHERE key = ANY(@keys)` query per reference member, through the same
  context. When the catalog has an entity of the target type in the same context
  (`AdminEntityReference.Target`, set when the catalog is built), the reads use its read pipeline
  base (host filters, its `e.Query`, not soft-deleted), and the service needs
  `entities.<target>.read`: the picker throws without it, the list and the detail page show the
  key without the text. An unregistered target has the host query filters only. The picker (`AdminEntityService.SearchReferenceAsync`, needs
  `read` and `create` or `update`) runs `ILIKE` over `search` with the escaped pattern, ordered by
  `display` and the key, at most 10 rows.
- **Lat/lng input.** A computed `AdminLatLng` field has two number inputs on the form; the form
  joins them to `lat, lng` and step 1 parses the pair (−90 to 90, −180 to 180; both blank is null).
- **Actions.** The runner and the action bar take the target types `AdminUserRef` and
  `AdminEntityRef(EntityKey, Id)` (`AdminActionRunner.RunAsync<TTarget>`,
  `AdminActionBar<TTarget>`). `AddEntity` adds the built-in actions (`entities.<key>.delete` bulk
  with `Delete`; `entities.<key>.restore` row, for deleted rows, with a named soft-delete filter)
  and the actions of `e.AddAction` (entity key set) to the `entities` module. For an entity
  target the runner checks the action permission and `entities.<key>.read` in a unit of work, then,
  inside `WriteAroundAsync`, `IAdminEntityService.InScopeAsync` (the read pipeline base has the
  key) before the action runs; a miss is `failed` / `not_found`. The built-in delete and restore
  call the service, which guards and audits itself (`ChecksItself`), so the runner does neither.
  With a handler the bulk delete calls `IAdminEntityHandler.DeleteAsync`; `CanRestore` is false
  (no restore, no deleted rows), because the handler has no restore.
- **Deleted rows.** With `e.SoftDelete(member, queryFilterName)` and `Delete`
  (`AdminEntity.CanRestore`), `AdminEntityQuery.Deleted` reads `IgnoreQueryFilters([name])` →
  `e.Query` → deleted only. It needs `entities.<key>.delete` too. The restore guard uses the same
  base and clears the member; audited as `entities.<key>.restore` with the row title.
- **Export.** `PrepareExportAsync` checks the query and `read` + `export` (+ `delete` for the
  deleted rows) in a unit of work and stores a ticket in `AdminEntityExportTickets` (singleton,
  in memory, 32 random bytes as base64url, 60 seconds, at most 1,000 live, bound to the admin ID
  and the security stamp claim). The endpoint `GET {prefix}/entities/{entity}/export?t=`
  (policy `AdminKit`, mapped in the admin branch) takes the ticket (404 when missing, used,
  expired, or of another session or entity), and `ExportAsync` checks the permissions again (403),
  then streams in a new DI scope inside `WriteAroundAsync` with `e.ExportTimeout`:
  `AsAsyncEnumerable()` over the list pipeline without paging, `Take(ExportMaxRows + 1)`, the
  list columns without sensitive members. Reference columns get their display texts in batches of
  500 rows from a second context (new DI scope; the export reader keeps the first connection),
  with the hidden references of the admin as on the list. `AdminEntityCsv` writes RFC 4180 with a BOM and the
  CSV injection rule by cell origin. A failure after the first byte aborts the response.
- AdminKit adds no table and no migration in schema `admin` for entities.

## UI text

The UI is in English in 0.x. Every string is in `.resx` resources and is read through
`IStringLocalizer`, so translations can be added later without code changes. Modules follow the
same rule.

The product name (`AdminKitOptions.ProductName`, default "AdminKit") and the optional logo
(`AdminKitOptions.LogoUrl`) are options, not strings: the sign-in header, the app bar and the
browser tab title (`{0} - {1}`) read them. The static sign-in pages use plain HTML forms styled by
the "Static sign-in pages" section of `adminkit.css` (dark mode through `prefers-color-scheme`);
MudBlazor's reset removes the border and background of native inputs and buttons, so that section
sets them all.

The theme: `AdminTheme` (internal) makes one `MudTheme` from the brand colour
(`AdminKitOptions.PrimaryColor`, default `#4F46E5`): neutral surfaces, an app bar with the surface
colour and a bottom border, and a light and a dark palette. The brand colour gets a light-mode and
a dark-mode variant with enough contrast. `AdminLayout` renders the light palette with
`MudThemeProvider` and the dark palette with `AdminDarkThemeStyle` under
`@media (prefers-color-scheme: dark)` (and under `data-theme="dark"`), so the system setting
selects it without a script, also on the static pages and before the circuit starts. The theme
switch (`AdminThemeSwitch`, three plain buttons in the app bar and under the sign-in card) sets
`data-theme` on `<html>` through `adminkit-theme.js`, which loads in the head, keeps the choice in
`localStorage` (per browser, not per admin account) and sets it before the first paint. If the
browser blocks storage, the choice is kept in memory only and resets to automatic on each full page
load. Automatic removes the attribute. `AdminKitOptions.ShowThemeSwitch = false` hides the switch and does not load
the script. The sign-in layout writes the same primary
colours as `--adminkit-primary*` tokens. The rest of the look (flat bordered cards and tables,
page header, menu, role editor cards) is the shell section of `adminkit.css`. Browser tests check
each page at 360 and 1280 px in light and dark mode (`SignInPageStyleTests`,
`ShellPageStyleTests`, and the packed-package host in `PackagedHostTests`).

The shell strings are in `Resources/AdminKitStrings.resx` (neutral = English), read through
`IStringLocalizer<AdminKitStrings>`. `[assembly: ResourceLocation("Resources")]` and
`[assembly: RootNamespace("AdminKit")]` keep this lookup independent of the host's
`LocalizationOptions.ResourcesPath`. With any host request culture and no translation, the
neutral (English) strings answer. A unit test fails on literal text in a `.razor` file and on a
key that is not in the `.resx` file.

## Security model

### Principles

- Admin identities are separate from app identities: other table, other scheme, other cookie.
- Deny by default. Every page, action and admin endpoint needs a permission. A routable page
  without `[AdminPermission]` fails the start. Only the admin's own profile, the dashboard shell
  and the sign-in pages are open to any admin or to anonymous users.
- One check (`IAdminAuthorization`) for pages, components, actions and endpoints. It reads
  current data, not claims frozen at sign-in.
- MFA (TOTP) is required for every admin by default (`o.Mfa = AdminMfaPolicy.Required`). A host
  can relax it to `SensitivePermissionsOnly`. MFA is a property of the session: the `amr` claim.
  `IAdminAuthorization` denies a sensitive permission in a session without `mfa` and sends the
  admin to enrollment or to a TOTP step-up. So the rule holds at action time, also after a role
  change in the same session.
- Every write is audited (see "Audit and transactions"). Secrets never leave the store that owns
  them.
- An admin can give only permissions that the admin holds. Only SuperAdmin manages admins and
  roles. The last active SuperAdmin cannot be removed or deactivated.

### Content Security Policy

The admin branch sends this policy:

```text
default-src 'self'; script-src 'nonce-{nonce}' 'strict-dynamic' 'self'; style-src 'self' 'unsafe-inline';
img-src 'self' data:; connect-src 'self'; font-src 'self'; object-src 'none';
frame-ancestors 'none'; base-uri 'self'; form-action 'self'
```

The nonce is 16 random bytes (base64), one per request, kept on the `HttpContext` (not in a
scoped service: the 404 page renders again in a new scope). Every `<script>` that the shell
renders has it. The headers are set in `Response.OnStarting`, so pages, errors and the empty
404, 403 and 429 responses of the branch get them:

| Header | Value | Where |
|---|---|---|
| `Content-Security-Policy` | The policy above. A host policy stays: both apply | HTML responses |
| `Strict-Transport-Security` | `max-age=31536000` (`o.Hsts`, default true) | HTTPS, not `localhost`, `127.0.0.1`, `::1`; never in place of a host header (`UseHsts`) |
| `X-Content-Type-Options` | `nosniff` | All (a host value stays) |
| `Referrer-Policy` | `no-referrer` | All (a host value stays) |
| `X-Frame-Options` | `DENY` (also in place of the `SAMEORIGIN` of antiforgery) | HTML |
| `Cache-Control` | `no-store` | HTML |
| `Permissions-Policy` | `camera=(), microphone=(), geolocation=()` | HTML (a host value stays) |

**Host header middleware.** `OnStarting` callbacks run in reverse order of registration, so a
host middleware before `MapAdminKit` that writes headers in its own `OnStarting` callback runs
after the admin one. On an admin request the branch replaces `IHttpResponseFeature` with one whose
header dictionary locks the admin `Content-Security-Policy`, `X-Frame-Options` and page
`Cache-Control` once they are set: a later write of a CSP adds the host policy next to the admin
one (both apply), other writes and removes of the locked headers do nothing. A middleware that
kept a reference to the header dictionary from before the branch can still replace them, so host
header middleware should skip the admin prefix (`app.UseWhen(c => !c.Request.Path.StartsWithSegments("/admin"), ...)`)
or append and not overwrite.

Blazor's own `frame-ancestors 'self'` policy of the interactive server endpoint is turned off
(`ContentSecurityFrameAncestorsPolicy = null`): the branch policy already has
`frame-ancestors 'none'` on every HTML response.

- `style-src 'unsafe-inline'` is required: Blazor and MudBlazor set `style` attributes, and
  `MudThemeProvider` renders an inline `<style>`. Nonces do not cover style attributes. So the
  XSS protection for styles rests on Razor encoding, not on the CSP.
- `script-src` has no `'unsafe-inline'`. With `'strict-dynamic'`, a CSP3 browser runs only
  scripts with the nonce and the scripts that they load (Blazor JS initializers, the `import()`
  of `adminkit-session.js`); it ignores `'self'`, so after an HTML injection a script URL of the
  own origin (an upload, a host file) without the nonce does not run. An older browser falls
  back to `'self'`.
- `connect-src 'self'` covers the Blazor hub WebSocket on the same origin.
- A test renders the sign-in pages, the enrollment page, the interactive shell (with its hub
  connection) and the 404 page in Chromium (Playwright) and fails on a CSP violation.

### Threats (admin embedded next to a public API)

| # | Threat | Control |
|---|---|---|
| T1 | The admin path is reachable from the internet, so attackers find it and try passwords | Lockout, rate limit on sign-in, MFA for all admins, uniform errors (no account enumeration). Optional `RequireHost` (separate host name) and IP allowlist (trusted forwarded headers only) |
| T2 | Scheme confusion: an app JWT opens an admin page or the hub, or the admin cookie calls the host API | The admin never sets the default scheme (it only keeps a host's implicit one); admin endpoints and the hub require the `AdminKit` policy; the cookie has `Path=/admin`. Integration tests check both directions |
| T3 | The host's pipeline changes admin behavior: a fallback or catch-all endpoint is selected for an admin path, or a global fallback policy needs JWT | The branch clears the selected endpoint and route values before its own routing; `MapAdminKit` throws after the host's `UseAuthorization`; an anonymous guard endpoint covers the implicit host authorization; static assets are `AllowAnonymous`. Integration tests use a host with a fallback endpoint and a catch-all route |
| T4 | Cross-site request forgery, including cross-site WebSocket hijacking of the Blazor hub | `SameSite=Strict`, antiforgery on SSR forms and admin endpoints, `Origin` check on the hub |
| T5 | Stored XSS: app users control their names and profile text, and the admin renders them | Razor encoding only; no `MarkupString` on data; CSP with script nonces (styles need `'unsafe-inline'`, see above); `frame-ancestors 'none'` |
| T6 | Privilege escalation through roles (an Admin grants SuperAdmin permissions) | Grant only held permissions; admin and role management only for SuperAdmin; built-in roles read-only; audit of every role change |
| T7 | Stale access in a long Blazor circuit after a role change or deactivation | Check at action time (with the MFA rule); security stamp revalidation of the circuit; "sign out everywhere" changes the stamp |
| T8 | Session theft | `HttpOnly`, `Secure`, short sliding expiry, absolute expiry, `__Secure-` cookie name, HSTS |
| T9 | Bootstrap abuse: a leaked setup token or password creates a SuperAdmin | Single-use, hashed, short-lived token, disabled when an active SuperAdmin exists, never logged; the CLI never takes a password as an argument |
| T10 | Secrets in audit or logs (passwords, reset tokens, store keys) | Redaction by attribute and by name; stores return no secrets; tests on the redaction |
| T11 | Audit tampering | Append-only table with `UPDATE`, `DELETE` and `TRUNCATE` triggers and a minimum retention; no update API; `audit.read` is read-only. Against code with the database role, only a separate runtime role helps (see "Database roles") |
| T12 | A forged client IP passes the IP allowlist | AdminKit uses only `RemoteIpAddress`; the host trusts forwarded headers from its own proxies only; warning on start |
| T13 | Mass assignment in entity CRUD (v0.4) | Only fields registered in code can be edited; server-side validation |
| T14 | A third-party module is malicious or careless | Modules run with full process trust. This is documented. Use only modules that you trust |
| T15 | Denial of service through many Blazor circuits | The hub requires sign-in; circuit limits and timeouts |
| T16 | Brute force or replay of MFA codes and recovery codes | Codes count toward lockout; a TOTP time step is accepted once (`totp_last_time_step`); recovery codes are hashed and single-use |
| T17 | Data Protection keys stored next to the data they protect | Opt-in only; the keys must be protected with a key outside the database; warning on start |
| T18 | Write access to the feature flags table sets any configuration key (`ConnectionStrings`, `Logging`, auth settings) | The configuration source holds declared keys and dynamic keys under the prefix only. A dynamic row outside the prefix, or one that a configuration value shadows, is ignored. The reader filters by the same declarations |
| T19 | The remote config endpoint leaks a value | Public keys only; authorization by default; no metadata; a secret-like key name stops the start (declared) or is refused (dynamic) |
| T20 | An AI agent with an MCP token follows instructions in admin data (prompt injection), or a token leaks | Read-only tokens by default; writes only for the opt-ins of the host and the admin's permissions; `confirm` is not counted as an approval; sensitive values masked; MFA grade only inside the window of the issuing session; per-token call, write and row limits; idle and absolute expiry, revoke and the token stamp; every write, reveal and audit read audited with `via = mcp`. See [mcp.md](mcp.md#prompt-injection-posture) |

## Extension and versioning policy

- SemVer. All packages have the same version. Before 1.0, a minor version may break the API;
  every break is in `CHANGELOG.md`.
- `Microsoft.CodeAnalysis.PublicApiAnalyzers` tracks the public API of every package
  (ADR-0009). Public `.razor` components follow ADR-0010.
- Public API: the abstractions, the options, `AddAdminKit`, `MapAdminKit`, the wrapper
  components and their parameters, the permission names. Not public API: markup, CSS, page
  layout, MudBlazor types, and the shell components in `AdminKit.Shell` (public only because a
  `.razor` component cannot be internal; `[EditorBrowsable(Never)]`). No public signature exposes a MudBlazor type (ADR-0002).
- The database schema belongs to AdminKit. Hosts must not write to schema `admin`. A schema
  change is a migration in a minor or major version, never in a patch.
- A new extension point is added to `IAdminModuleBuilder`, never as a new member on
  `IAdminModule`, so a module from an earlier version still compiles.
- A new dependency needs an ADR (ADR-0008).

## Testing strategy

| Level | Tools | What |
|---|---|---|
| Unit | xUnit | Permission resolution, built-in role sets, the MFA rule, redaction, TOTP against the RFC 6238 test vectors and time-step replay, options validation |
| Components | bUnit | Wrapper components; a component without the permission does not render its action |
| Integration | `WebApplicationFactory` + Testcontainers PostgreSQL | A test host with JWT bearer for its API, Identity for app users, a fallback endpoint and a catch-all route. Sign-in, lockout, MFA, setup token, invitations, CLI commands, migrations from an empty database |
| Deny matrix | Integration | For every registered page, action and admin endpoint: a caller without the permission is denied, and a sensitive permission without MFA is denied (#5) |
| Start checks | Integration | A routable page without `[AdminPermission]` fails the start |
| Security | Integration + browser | Scheme isolation both ways (T2), host endpoint selection (T3), cookie flags, headers, antiforgery, audit triggers (`UPDATE`, `DELETE`, `TRUNCATE`), no CSP violation on the main pages |
| UI styles | Integration + browser | Every static sign-in page in Chromium (Playwright) at 360 and 1280 px, light and dark: `adminkit.css` is loaded, every input and button has a border or background, padding, the theme font and the theme button colour, no horizontal overflow, the header shows `AdminKitOptions.ProductName` and the logo. The pages after sign-in, also the entity list and detail page, get the same checks. No screenshot comparison |
| Entities | Unit + integration | Registration and start checks against an Npgsql model without a database; the query pipeline against test contexts in schema `app` of the Testcontainers database (a pooled context and a context factory; Guid and int keys, enum as text, `jsonb`, an owned type, a child collection, a base scope, `timestamp without time zone`, a timeout); the write path (create, update, soft and hard delete, the `xmin` conflict, the scope guard, the audit content, a computed setter, a restricting foreign key) |
| Migrations | Integration | No pending model changes; migrations apply on an empty database and again with no changes |

Tests use `TimeProvider` fakes for lockout, expiry and TOTP time steps. CI runs them on every
pull request (#1).

## Decisions

| Topic | Decision | ADR |
|---|---|---|
| Hosting model | Embedded in the host, shipped as a Razor Class Library | [0001](adr/0001-embedded-razor-class-library.md) |
| UI | Blazor Interactive Server + MudBlazor behind wrapper components | [0002](adr/0002-blazor-server-mudblazor.md) |
| Storage | Own `AdminKitDbContext`, migrations and schema `admin`; PostgreSQL only, version 16 or later | [0003](adr/0003-own-dbcontext-admin-schema.md) |
| Admin auth | Separate cookie scheme on the admin path; TOTP MFA for all admins; lockout; no open registration | [0004](adr/0004-separate-admin-auth-scheme.md) |
| Authorization | Permissions declared by modules; roles are permission sets | [0005](adr/0005-permission-based-rbac.md) |
| Extension | `IAdminModule`; built-in modules use the same API | [0006](adr/0006-module-api.md) |
| App users | One `IAdminUserStore` per user type, implemented by the host | [0007](adr/0007-user-stores-per-type.md) |
| Dependencies | What each package may reference | [0008](adr/0008-dependency-policy.md) |
| Versioning | Public API tracking and SemVer | [0009](adr/0009-public-api-tracking.md) |
| Razor components | Public `.razor` components and the public API analyzers | [0010](adr/0010-razor-components-public-api.md) |

## Maintainer decisions (2026-12-04)

| Question | Decision |
|---|---|
| MFA for all admins | Required by default; a host can relax it to sensitive permissions only |
| QR code for TOTP enrollment | Yes, with a small dependency-free QR package that writes SVG (ADR-0008) |
| Data Protection keys in schema `admin` | Opt-in, with a warning; keys protected by a key outside the database |
| Event bus | In-process, at most once in 0.x; a durable outbox comes with #15 |
| Audit tamper evidence | Append-only triggers only; no hash chain |
| API tokens for admin endpoints | Not in 0.x |
| Admin SSO (OIDC) | Later, as a separate package |
| UI language | English in 0.x; all strings in resources |
| Manual grants with store purchases | Combined in `StoreBilling.Entitlements` (store-billing-dotnet#37) |
| `AdminKit.Abstractions` | Confirmed |

## Open questions

None at the moment.
