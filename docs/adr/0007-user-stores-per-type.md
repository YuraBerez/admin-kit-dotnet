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

## Amendment (2026-12-04, #8)

The implementation plan ([users.md](../plans/users.md)) changes two details. The decision stays.

- **Registration on the builder.** The host calls
  `AddAdminKit(...).AddUserStore<TStore>("customer", t => ...)`, not an option. The key, the
  display name and the fields come from the call, so no store instance and no DI are needed at
  registration. The store is a keyed scoped service; AdminKit resolves it in a new scope for
  each call.
- **Capability interfaces instead of a flag.** `IAdminUserStore` has only `SearchAsync` and
  `FindAsync`. Each write is an optional interface: `IAdminUserProfileStore`,
  `IAdminUserEmailStore`, `IAdminUserPasswordStore`, `IAdminUserBlockStore`. The capabilities are
  the interfaces that the store type implements; `AdminUserTypeOptions.Capabilities` can only
  turn one off. A store does not write methods that throw `NotSupportedException`, and a later
  capability is a new interface, not a break.
- **Type scope.** A store sees and changes only users of its own type. An ID of another type is
  "not found". AdminKit also builds every permission from the registered key and reads the user
  with `FindAsync` of the same store before a write or a tab.

## Amendment (2026-12-05, #9)

The Identity plan ([identity.md](../plans/identity.md), Q3) narrows one line. The decision stays.

- `AdminKit.Identity` implements the store over `UserManager<TUser>` for any `TUser` that derives
  from `IdentityUser<TKey>`. Search, filters and sort need the Identity members in expressions.
  A host with another user model writes its own store.
- Consequence: `AdminKit.Identity` takes a required per-type filter
  (`AddIdentityUsers<TUser>(key, filter, configure)`). The store applies it to every query, every
  lookup by ID and the result of a custom search, and the start fails when the filter reads a
  member that the store writes.
