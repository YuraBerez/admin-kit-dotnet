# ADR-0006: One module API (`IAdminModule`) for built-in and third-party modules

Status: ACCEPTED
Date: 2026-12-04

## Context

Hosts need their own pages and actions. Packages (subscriptions, feature flags, A/B tests) need
the same. If built-in features use private hooks, third-party modules cannot do the same things.

## Options

1. **Closed admin** with options only. Not enough for host-specific work.
2. **Run-time plugins** that load assemblies from a folder. Complex, and hard to secure and
   version.
3. **Compile-time modules**: classes that implement `IAdminModule` and are registered in
   `AddAdminKit`.

## Decision

Option 3. `IAdminModule.Configure(IAdminModuleBuilder)` registers: permissions, pages and routes,
menu items, actions on app users and entities, user-detail tabs, dashboard widgets, admin
endpoints (admin cookie), client endpoints (mapped by the host under the host's own auth), user
segment attributes, and handlers on the in-process event bus. Built-in modules (users, admins,
roles, audit, subscriptions) use only this API.

An action runner handles the shared steps of an action: permission check, confirmation, required
reason, audit entry, events after the commit.

## Consequences

- Built-in modules prove that the API is complete.
- Modules run with full process trust. The documentation says to use only trusted modules.
- New extension points are added to `IAdminModuleBuilder`, not to `IAdminModule`, so older
  modules still compile.
- The event bus is in-process and at most once. A durable outbox may come later.
