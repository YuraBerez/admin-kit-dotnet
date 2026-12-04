# 0005. Permission-based authorization; roles are permission sets

- Status: ACCEPTED
- Date: 2026-12-04

## Context

Modules from different packages add pages and actions. Hosts need roles that fit their team, and
they must not edit AdminKit code to add one.

## Options

1. **Fixed roles checked in code** (`IsInRole("Admin")`). Every new role needs a code change in
   every module.
2. **ASP.NET Core policies per feature**, defined by the host. Modules cannot ship their own
   rules.
3. **Permissions declared by modules; roles are sets of permissions.**

## Decision

Option 3.

- Each module declares its permissions. Names are lowercase segments with dots:
  `<module>[.<scope>].<action>`. The first segment is the module ID, the last is the action; a
  middle segment is used only when the module has more than one scope of the same action (for
  example one per user type). Examples: `audit.read`, `billing.grant`, `billing.catalog`,
  `users.customer.read`, `users.customer.reset_password`.
- A permission can be marked sensitive. A sensitive permission needs an MFA session.
- Built-in roles: SuperAdmin (every permission, including admins, roles and settings), Admin
  (permissions that their module grants to Admin), Manager (permissions granted to Manager,
  mostly read and limited actions). Their sets come from code at start and are read-only in the
  UI.
- Custom roles: created in the UI, or seeded from code
  (`o.AddRole("Support", "users.customer.read")`).
- One service, `IAdminAuthorization`, checks a permission for pages, components, actions and
  admin endpoints. It reads the current permission set (short cache, cleared on change), so a
  role change takes effect without a restart.
- An admin can give only permissions that the admin holds.

## Consequences

- Modules ship with their permissions. Hosts make roles without code.
- Hidden menu items are a convenience, not a control. Every action checks again on the server.
- A deny-matrix test runs every registered page, action and endpoint without the permission.
- Permission names are public API. A rename is a breaking change.
- Issue #5's `users.read` becomes `users.<type>.read`, because permissions are per user type
  (#8).
