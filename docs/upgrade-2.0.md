# Upgrade from 1.x to 2.0

This guide moves a host from AdminKit 1.x (1.2.1 or earlier) to AdminKit 2.0. Each breaking
change has two parts: what changed, and the exact edit that your host makes.

> **Status: skeleton.** AdminKit 2.0.0 is not released. The sections below are filled in by the
> change that makes each break. The scope is in
> [ADR-0025](adr/0025-2.0-release-scope.md).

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

- What you must do: to be filled in. A host that does not add the package applies the new
  migrations only.
- What the migrations add: to be filled in.
- How to turn it on: add the package and call `AddMcp(...)` on the AdminKit builder; `MapAdminKit`
  maps the endpoint. A host MCP server in the same process must be stateless. See
  [mcp.md](mcp.md).

## Migrations

To be filled in.
