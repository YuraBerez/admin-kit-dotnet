# 0007. One `IAdminUserStore` per app user type, implemented by the host

- Status: ACCEPTED
- Date: 2026-12-04

## Context

A host can have several kinds of app users (for example customers and partners), each with its
own table and rules. The admin must search, edit, block and help these users without owning
their data or seeing their credentials.

## Options

1. **Read the host's user tables directly** through a generic EF Core mapping. Skips the host's
   rules and events and needs a model of every host schema.
2. **Support only ASP.NET Core Identity.** Many hosts use other user models.
3. **A store contract per user type**, implemented by the host. A ready adapter for Identity.

## Decision

Option 3. The host registers one `IAdminUserStore` per user type (`o.AddUserStore<T>()`). The
store gives the type key, display name, profile fields and capabilities, and implements search,
details, profile update, email change request, password reset request and block.

- Email change: the host sends the confirmation to the new address; the change applies after
  confirmation.
- Password reset: the host creates the token and sends the message. The admin never sees
  passwords or tokens.
- Permissions are per type: `users.<type>.read`, `.edit`, `.change_email`, `.reset_password`,
  `.block`.
- `AdminKit.Identity` implements the store over `UserManager<TUser>` for any `TUser`.

## Consequences

- The host keeps its rules, validation and side effects (for example revoking tokens on block).
- AdminKit stores no app user data, only user IDs in audit entries and in module tables.
- A store can support only some actions. The UI hides the others, and the runner rejects them.
