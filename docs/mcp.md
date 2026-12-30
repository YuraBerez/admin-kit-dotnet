# MCP server

`AdminKit.Mcp` lets an AI agent (an MCP client) read and change admin data through the admin
services. Decision: [ADR-0024](adr/0024-mcp-server-package.md).

> **Status.** This version has the module, the options and their start checks, the endpoint with its
> own bearer scheme, the isolation from a host MCP server, the personal tokens and the token UI. The
> server has no tools yet. The request pipeline and the tools come in later versions of 2.0.

## Install

```bash
dotnet add package AdminKit.Mcp
```

Use the same version as `AdminKit` and the provider package. `AdminKit.Mcp` needs exactly the same
version of `AdminKit`, because it uses internal types of the core.

## Add the server

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddEntity<ShopDb, Product>("products", e => { /* ... */ })
    .AddMcp(mcp =>
    {
        mcp.Entity("products", e => e.AllowCreate().AllowUpdate().AllowActions("entities.products.delete"));
        mcp.Entity("customers", e => e.AllowUpdate().RevealSensitive());
        mcp.ExcludeEntity("payments");       // not readable over MCP
        mcp.FeatureFlags.AllowWrites = true;  // needs AddFeatureFlags; off by default
    });

app.MapAdminKit(); // also maps {prefix}/adminkit_mcp
```

`AddMcp` adds the module `adminkit_mcp` with two permissions. No built-in role has them: give them
to a role on the roles page.

| Permission | Sensitive | Use |
|---|---|---|
| `adminkit_mcp.use` | no | Issue and list own tokens; every MCP call |
| `adminkit_mcp.tokens.manage` | yes | List and revoke the tokens of other admins |

An admin revokes own tokens with no permission: a revoke only removes access.

## Options

| Option | Default | Range |
|---|---|---|
| `Entity(key, e => ...)` | every registered entity is readable | `AllowCreate()`, `AllowUpdate()`, `AllowActions(ids)`, `RevealSensitive()` |
| `ExcludeEntity(key)` | none | the entity is not readable over MCP |
| `FeatureFlags.AllowWrites` | `false` | needs the feature flags module |
| `MaxTokenLifetime` | 30 days | 1 to 30 days |
| `TokenIdleTimeout` | 7 days | 1 to 7 days |
| `RowBudgetPerHour` | 1,000 | 50 to 10,000 |
| `RateLimits.CallsPerMinute` | 120 | above 0 |
| `RateLimits.WriteCallsPerMinute` | 20 | above 0, at most `CallsPerMinute` |
| `RateLimits.FailedAuthenticationsPerMinute` | 10 | above 0 |

`AddMcp` throws `ArgumentOutOfRangeException` for a number out of its range. The start (the
validation of `AdminKitOptions`) fails with one message for each of these errors, all in one
exception:

- `Entity` or `ExcludeEntity` names an entity that is not registered, or one key is in both.
- `AllowCreate()` or `AllowUpdate()` on an entity that does not enable the operation.
- `AllowActions` names an action that the entity does not have. The entity has its own actions
  (`e.AddAction`), `entities.<key>.delete` when it enables Delete, and `entities.<key>.restore` when
  it can restore soft-deleted rows.
- `RevealSensitive()` without `AllowUpdate()`.
- `AllowUpdate()` on an entity without an EF concurrency token, or with a token of a type that the
  version text cannot encode. Supported: `uint` (PostgreSQL `xmin`), `byte[]` (SQL Server
  `rowversion`), `int`, `long`, `Guid`, `DateTime`, `DateTimeOffset`, also as nullable types.
- `FeatureFlags.AllowWrites` without the feature flags module.

## Endpoint

The endpoint is `{prefix}/adminkit_mcp` (for example `/admin/adminkit_mcp`), inside the admin branch.
So the host and IP allowlist, the security headers and the forwarded-headers rules of the branch
apply to it. It is stateless Streamable HTTP: the SDK maps `POST` only.

- The endpoint authenticates the bearer scheme `AdminKit.Mcp` only, never the admin cookie.
- A request without a valid token gets `401` with `WWW-Authenticate: Bearer`, never the login
  redirect.
- A request that carries the admin cookie gets `401` with
  `WWW-Authenticate: Bearer error="invalid_request"`, also with a token.
- A request with an `Origin` header gets `403`. MCP clients are not browsers.
- `GET` and `DELETE` reach a marked catch-all, never the MCP handler: `401` without a token.

## Tokens

An admin issues a personal token for an agent. The token is `akmcp_` and 32 random bytes in
base64url (49 characters). It shows once, at issue. AdminKit keeps only its SHA-256 hash and the
first 12 characters (a display prefix), and never logs or audits the token.

- **Issue** needs `adminkit_mcp.use` and an admin cookie session (a token cannot issue a token). The
  admin gives a name (1 to 100 characters), a lifetime of 1, 7 or 30 days (only the lifetimes up to
  `MaxTokenLifetime`; a longer one is refused, not cut) and the "read only" flag (on by default). An
  admin has at most 10 usable tokens. A token issued in an MFA session is MFA-grade until
  `Session.AbsoluteTimeout` after the issue (8 hours by default), but not after its expiry. This
  time is stored; a later change of the option does not change it.
- **Use**: `Authorization: Bearer <token>` on `POST {prefix}/adminkit_mcp`. Every call also needs
  `adminkit_mcp.use` (`403` without it). A sensitive permission passes only while the token is
  MFA-grade.
- **Revoke**: an admin revokes own tokens. An admin with `adminkit_mcp.tokens.manage` (MFA session)
  revokes the tokens of another admin whose permissions the own permissions cover.

### What ends a token

A token stops when:

- it expires, or it is revoked;
- it is not used for `TokenIdleTimeout` (7 days by default; from the creation for a token that was
  never used);
- the admin is deactivated;
- the token stamp of the admin changes. These actions change it: a password change or reset (own,
  by a reset link, or `admin-kit reset-password`), "sign out everywhere" (own or by an admin), a
  role change, deactivate and reactivate, a 2FA reset (by an admin or `admin-kit reset-mfa`), a new
  2FA enrollment or re-enrollment, and a new set of recovery codes.

A normal sign-out does not stop the tokens. "End other sessions" on the sessions page does not stop
them either. A lockout after wrong passwords does not stop them (as for cookie sessions).

### Token UI

`AddMcp` adds a section "MCP tokens" to two pages of the core. It needs no host code.

- `/profile/sessions` (an admin with `adminkit_mcp.use`): the list of the own usable tokens (name,
  token start, read only, MFA-grade until, created, expires, last used, last IP), "New token" and
  "Revoke" (after a confirm).
- `/admins/{id}/sessions` (an admin with `adminkit_mcp.tokens.manage` and an MFA session): the list
  and "Revoke" for that admin. This section cannot create a token.

The create dialog asks for a name (at most 100 characters), a lifetime (1, 7 or 30 days, only up to
`MaxTokenLifetime`; 7 days is the default) and "read only" (on by default). It says whether the new
token is MFA-grade and until when; a session without an MFA step gets a link to the step-up page
first. After "Create token" the dialog shows the token once, with a copy button. The text lives only
in the dialog: it is cleared when the dialog closes, it is not in a toast, a log or the audit log,
and a later page load never shows it. The strings are in the module resources (English).

The sections plug into the core through `AdminSessionsSection`, an internal registration that the
pages `/profile/sessions` and `/admins/{id}/sessions` render below the session list. It is not a
host extension point.

The token UI shows this text at issue: "This token stops when you change or reset your password,
sign out everywhere, get a role change, are deactivated or reactivated, reset or re-enroll
two-factor authentication, or make new recovery codes. A normal sign-out does not stop it."

Each instance keeps the state of a found token for 10 seconds. A revoke works at once on the
instance that revoked; another instance, and the actions above, stop reads within 10 seconds. A
write and a reveal read the token and the admin from the database again, so they stop at once.
AdminKit writes the last use (to the minute, with the address with its host part cleared) at most
once a minute for each token. Rows that expired or were revoked more than 30 days ago are deleted
once a day; the audit log keeps their history (`adminkit_mcp.token.create`, `.revoke`, and
`.rejected` for a known token that was refused, at most once a minute for each token and reason).

### Failed authentications

Each client address (an IPv6 address counts as its /64) can fail 10 authentications a minute
(`RateLimits.FailedAuthenticationsPerMinute`); then the endpoint answers `429` with `Retry-After`
and does no database read. Only failures count, so many valid calls from one address pass. A valid
token that the instance found in the last 10 seconds passes also from a blocked address; another
valid token from that address can get `429` until the minute ends. Many requests in flight at the
same time can each read the database once before the limit counts them.

The address is `HttpContext.Connection.RemoteIpAddress`. Behind a proxy, call `UseForwardedHeaders`
with `KnownProxies` or `KnownNetworks` before `MapAdminKit`, as for the sign-in limit. Without it,
all clients share the partition of the proxy.

## A host MCP server in the same process

The MCP SDK has one set of server options and one set of transport options for each process.
AdminKit isolates its endpoint as follows:

- AdminKit does not register its tools as `McpServerTool` services, so a host `MapMcp` endpoint never
  lists or runs an AdminKit tool.
- AdminKit wraps `HttpServerTransportOptions.ConfigureSessionOptions`. On a host endpoint the wrapper
  calls the host delegate only. On the AdminKit endpoint it does not call the host delegate. It sets
  the AdminKit tools, removes the prompts and resources, sets new `Handlers` and `Filters` (only the
  AdminKit call-tool filter), resets `RequestHandlers`, and sets the server name, version and
  instructions. It also resets `ProtocolVersion`, `KnownClientInfo`, `KnownClientCapabilities` and
  `Capabilities`.
- A call-tool filter on the AdminKit endpoint runs only the AdminKit tool instance with its own name.

Rules for the host:

- The host MCP server must be stateless (`SessionMode = Stateless`, the default of the SDK 2.x).
  `MapAdminKit` throws for `Stateful` and `StatefulForInitializeClients`. AdminKit does not set
  `SessionMode`, so it never changes the mode of a host server silently.
- Set your `ConfigureSessionOptions` in `services.Configure<HttpServerTransportOptions>(...)` or in
  `WithHttpTransport(...)`. AdminKit wraps it. A `PostConfigure` that replaces or wraps the delegate
  after `AddMcp` makes `MapAdminKit` throw. If the transport options change after the start, the
  AdminKit endpoint answers `500`.
- `RunSessionHandler` (experimental in the SDK) runs for every MCP endpoint, also for the AdminKit
  endpoint. AdminKit cannot reset it for one endpoint. Host code is trusted, so AdminKit logs one
  warning at the start and allows it. Make sure that it does not read or change the admin requests.

### Host settings that apply before the reset

The SDK handler reads some host values from `IOptions<McpServerOptions>` before
`ConfigureSessionOptions` runs, so they also apply on the AdminKit endpoint:

- `ProtocolVersion`: a host that pins one protocol version makes the AdminKit endpoint refuse the
  other versions with `400` (the server of the request then has no pin).
- The `Mcp-Name` and `Mcp-Param-*` header checks: the handler reads the host `RequestHandlers` and
  the host `ToolCollection`. A host tool whose name is also an AdminKit tool name, with
  `x-mcp-header` parameters, changes which headers the handler accepts for a call of that name.

These checks only accept or refuse the request. No host tool, handler or filter runs on the
AdminKit endpoint. Do not give a host tool the name of an AdminKit tool.

### A newer SDK than AdminKit knows

The SDK range is `[2.4.1, 3.0.0)`, so a host can run a 2.x that is newer than this AdminKit. At map
time `MapAdminKit` compares the public members of `McpServerOptions` and
`HttpServerTransportOptions` with the members that this AdminKit knows:

- An unknown member whose type can carry host code (a delegate or an event, an interface or an
  abstract type, a container type such as `Handlers` or `Filters`, or a collection or dictionary of
  these) stops the start. The message names the member and the SDK version: AdminKit.Mcp does not
  know this SDK option, so upgrade AdminKit.Mcp.
- An unknown plain value member (a primitive, a string, a `TimeSpan`, an enum, a `Version`, a
  nullable or a collection of these, or a sealed record of these) gives one warning at the start.

## SDK versions

`AdminKit.Mcp` references `ModelContextProtocol.AspNetCore` with the range `[2.4.1, 3.0.0)`. NuGet
takes the lowest version, so a host gets 2.4.1 unless its own packages ask for a newer one. CI tests
2.4.1 and the newest 2.x.

A host that takes 2.5.0 or later gets app-local 11.x copies of `Microsoft.Extensions.*` abstraction
assemblies. Servicing of the shared framework no longer updates these assemblies in that host: the
host must take their package updates itself. A host that also references a 10.x version of one of
these packages gets NU1605 (downgrade) and must raise its reference.
