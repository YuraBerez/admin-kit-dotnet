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

What changed: to be filled in.

Edit: to be filled in.

### The module-pages `AddStoreBilling` has a new name

What changed: to be filled in.

Edit: to be filled in.

### `QuizAnswersRequest` has a new namespace

What changed: to be filled in.

Edit: to be filled in.

### `AddAdminFiles` is removed

What changed: to be filled in.

Edit: to be filled in.

## New: the `AdminKit.Mcp` package

`AdminKit.Mcp` lets an AI agent (an MCP client) read and change admin data through the admin
services ([ADR-0024](adr/0024-mcp-server-package.md)). It is optional.

- What you must do: to be filled in. A host that does not add the package applies the new
  migrations only.
- What the migrations add: to be filled in.
- How to turn it on: to be filled in.

## Migrations

To be filled in.
