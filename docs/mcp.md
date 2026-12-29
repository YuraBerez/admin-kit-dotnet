# MCP server

`AdminKit.Mcp` lets an AI agent (an MCP client) read and change admin data through the admin
services. Decision: [ADR-0024](adr/0024-mcp-server-package.md).

> **Status.** This version has the package skeleton only: the module, the options and their start
> checks, the endpoint with its own bearer scheme, and the isolation from a host MCP server. The
> server has no tools yet, and no token is accepted yet: every request gets `401`. The tokens, the
> request pipeline and the tools come in later versions of 2.0.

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
| `adminkit_mcp.use` | no | Issue, list and revoke own tokens; every MCP call |
| `adminkit_mcp.tokens.manage` | yes | List and revoke the tokens of other admins |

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
