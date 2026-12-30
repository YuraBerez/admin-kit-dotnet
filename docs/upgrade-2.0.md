# Upgrade from 1.x to 2.0

This guide moves a host from AdminKit 1.x (1.2.1 or earlier) to AdminKit 2.0. Each breaking
change has two parts: what changed, and the exact edit that your host makes.

The scope is in [ADR-0025](adr/0025-2.0-release-scope.md). The full list of changes is in the
[CHANGELOG](../CHANGELOG.md).

1.x stays at 1.2.1 and gets critical fixes only. From 2.0.0 the compatibility policy of 1.x
applies to 2.x ([ADR-0020](adr/0020-1x-compatibility-policy.md), carried over by ADR-0025).

## Before you start

1. Back up the admin database. Migrations only go forward. There is no down migration.
2. Update to 1.2.1 first and fix all warnings of deprecated members.
3. Use the same version for all AdminKit packages.
4. If you use `ExperimentKit.AdminKit`, update it to a version whose range includes AdminKit 2.0.

## Breaking changes

### `UseNpgsql` becomes `UsePostgreSql`

What changed: the AdminKit options method of the package `AdminKit.PostgreSql` has the name
`UsePostgreSql`, as the provider is PostgreSQL. The signature and behavior are the same. `UseNpgsql` is
removed, with no alias. The method `UseNpgsql` of EF Core (`DbContextOptionsBuilder`) is not part of
AdminKit and does not change. The start-check messages name `UsePostgreSql`.

Edit:

```csharp
// 1.x
builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString));
// 2.0
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString));
```

### The module-pages `AddStoreBilling` has a new name

What changed: `AdminKitBuilder.AddStoreBilling(...)` of the package `AdminKit.StoreBilling` is now
`AddBilling(...)`. It follows the other module calls (`AddFiles`, `AddQuiz`, `AddFeatureFlags`,
`AddChallenges`): the name of the module, whose ID is `billing`. It no longer has the name of
`services.AddStoreBilling()` of the StoreBilling package, which does not change. The start-check
messages begin with `AddBilling:`.

Edit:

```csharp
// 1.x
builder.Services.AddStoreBilling().AddEntitlements(...);
builder.Services.AddAdminKit(o => o.UseNpgsql(cs))
    .AddStoreBilling(b => b.MapUserType("customer"));
// 2.0
builder.Services.AddStoreBilling().AddEntitlements(...);   // unchanged
builder.Services.AddAdminKit(o => o.UsePostgreSql(cs))
    .AddBilling(b => b.MapUserType("customer"));
```

### `QuizAnswersRequest` has a new namespace

What changed: the record `QuizAnswersRequest` (the body of the quiz answers request) moves from the
namespace `Microsoft.AspNetCore.Builder` to `AdminKit.Quiz`. `MapQuizEndpoints` stays in
`Microsoft.AspNetCore.Builder`.

Edit: add the namespace where your code names the type.

```csharp
// 1.x: found through using Microsoft.AspNetCore.Builder;
var body = new QuizAnswersRequest(clientId, 2, answers);
// 2.0
using AdminKit.Quiz;
var body = new QuizAnswersRequest(clientId, 2, answers);
```

### `AddAdminFiles` is removed

What changed: `AddAdminFiles`, deprecated in 1.2.0, is removed. `AddFiles` has the same signature and
behavior.

Edit:

```csharp
// 1.x
builder.Services.AddAdminKit(o => o.UseNpgsql(cs)).AddAdminFiles(o => o.PublicBaseUrl = url);
// 2.0
builder.Services.AddAdminKit(o => o.UsePostgreSql(cs)).AddFiles(o => o.PublicBaseUrl = url);
```

## New: the `AdminKit.Mcp` package

`AdminKit.Mcp` lets an AI agent (an MCP client) read and change admin data through the admin
services ([ADR-0024](adr/0024-mcp-server-package.md)). It is optional.

- What you must do: a host that does not add the package does nothing for it, except apply the new
  migrations (see below). No existing call, option or permission changes.
- What the package adds: the module `adminkit_mcp`, the permissions `adminkit_mcp.use` and
  `adminkit_mcp.tokens.manage` (sensitive), both granted to no built-in role, and the endpoint
  `{prefix}/adminkit_mcp` (`POST` only) with its own bearer scheme `AdminKit.Mcp`. An admin issues a
  personal token on `/profile/sessions`; an agent sends it as `Authorization: Bearer <token>`. Every
  entity write and every action is opt-in for each entity (`AdminMcpOptions.Entity(...)`).
- How to turn it on: add the package and call `AddMcp(...)` on the AdminKit builder; `MapAdminKit`
  maps the endpoint. A host MCP server in the same process must be stateless. See
  [mcp.md](mcp.md).
- Issuing a token needs a fresh proof in the create dialog: a current TOTP code, or the password for an
  admin without MFA. A read-write token also needs an MFA session. A stolen cookie session alone cannot
  make a token. Failures count toward the sign-in lockout, and a TOTP code works once. Admins must have
  MFA or a password at hand; no host code changes.
- An entity with a handler needs `TrustHandler()` in its MCP opt-in (see [mcp.md](mcp.md)).
- The package needs `ModelContextProtocol.AspNetCore` `[2.4.1, 3.0.0)`.

## Migrations

Apply the migrations of the provider package before the 2.0 version runs, as for every AdminKit
migration (`migrate`, or the migration bundle of your host). All three are additive: they add a table or a
nullable column, change no existing data and have no down migration. Back up the admin database first.

| Migration | What it adds | Who needs it |
|---|---|---|
| `McpTokens` | The table `admin.mcp_tokens` (`admin_mcp_tokens` on SQLite) for the personal bearer tokens of `AdminKit.Mcp`. The token itself is never stored, only its hash and a display prefix. | Every host (the provider packages ship it). Only a host with `AddMcp` writes to it. |
| `AuditVia` | The nullable column `via` (text, at most 20 characters) on the audit entries. It is null for the admin UI and for every existing row, and `mcp` for an entry that an MCP call causes. The audit page shows a "via MCP" badge and has a `via` filter (`?via=mcp`). | Every host. The append-only guard triggers of the audit log are not changed. |
| `AdminTokenStamp` | The nullable column `token_stamp` on the admins (no backfill). A password change or reset, and the other actions that renew the security stamp, also renew it, so the tokens of that admin stop. | Every host. |

If you grant the rights of the runtime database role by hand, grant `SELECT`, `INSERT`, `UPDATE` and
`DELETE` on the new table `mcp_tokens`. `migrate --grant-to` does it for you. The shipped migrations
of 1.x do not change.
