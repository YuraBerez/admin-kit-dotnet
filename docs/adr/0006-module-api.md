# 0006. One module API (`IAdminModule`) for built-in and third-party modules

- Status: ACCEPTED
- Date: 2026-12-04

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

Option 3. `IAdminModule.Configure(IAdminModuleBuilder)` registers: permissions, pages, menu items,
actions on app users and entities, user-detail tabs, dashboard widgets, admin endpoints (admin
cookie) and handlers on the in-process event bus. Built-in modules (users, admins, roles, audit,
subscriptions) use only this API.

- **Pages.** Blazor builds routes only from `[Route]` (`@page`) attributes in known assemblies.
  So a module adds its assembly (`AddPages(assembly)`), and the permission of a page has one
  place: `[AdminPermission]` on the component. The start fails when a routable component in a
  page assembly has no `[AdminPermission]` (or the explicit `[AdminAnyAdmin]`), and lists the
  type names it rejects. The router cannot filter inside an assembly, so a page assembly holds
  admin pages only: module pages live in their own Razor Class Library, never in the host's
  assembly. Menu items point to a page type and take its permission.
- **Action runner.** It handles the shared steps of an action: permission and MFA check,
  confirmation, required reason, audit entries, events after the commit.
- **Event bus.** In-process, after the commit, at most once in 0.x.
- **Later, with their first user (#15):** client endpoints for app clients and user segments.
  Client endpoints will require the host's authorization by default; the host opts out
  explicitly. A durable outbox for events comes at the same time.

## Consequences

- Built-in modules prove that the 0.1 API is complete. Extension points without a user are not
  shipped.
- Modules run with full process trust. The documentation says to use only trusted modules.
- New extension points are added to `IAdminModuleBuilder`, not to `IAdminModule`, so older
  modules still compile.

## Notes

- 2026-12-04 (#7): the 0.1 API ships without admin endpoints and without the public event bus,
  because no 0.1 module uses them (the rule above: an extension point without a user is not
  shipped). They come as new `IAdminModuleBuilder` members with their first user (an export;
  follow-up #38 for events). `AddAdminKit` returns `AdminKitBuilder`, and modules are registered
  on it (`AddModule<T>()`), not on the options. Plan: [plans/modules.md](../plans/modules.md).
