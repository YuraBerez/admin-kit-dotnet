# ADR-0004: Separate admin authentication scheme with MFA

Status: ACCEPTED
Date: 2026-12-04

## Context

The admin runs in the same process as a public API. The host has its own app users and often its
own authentication (JWT bearer, cookies, ASP.NET Core Identity). Admin accounts have far more
power than app users.

## Options

1. **Reuse app users** with an admin flag or role. An app account compromise becomes an admin
   compromise, and the admin depends on the host's auth design.
2. **External identity provider only** (OIDC). Strong, but many small hosts do not have one.
3. **Own admin accounts and an own cookie scheme**, separate from the host's.

## Decision

Option 3. Admin accounts live in schema `admin`. AdminKit registers the cookie scheme `AdminKit`
and never changes the default scheme. The cookie has `Path` set to the admin prefix, `HttpOnly`,
`Secure`, `SameSite=Strict`, a short sliding lifetime and an absolute limit. AdminKit uses the
ASP.NET Core Identity core services (password hasher, lockout, TOTP) for its own `AdminAccount`
type, with stores on `AdminKitDbContext`. It does not use the Identity UI or `IdentityDbContext`.

- MFA with TOTP and hashed single-use recovery codes. MFA is required for every admin whose roles
  hold a sensitive permission.
- Lockout after failed attempts; rate limit on sign-in; uniform error messages.
- No open registration. The first SuperAdmin comes from the `admin-kit create-superadmin`
  command or from a one-time setup token. Other admins come by invitation.
- The security stamp changes on a password, MFA or role change and on "sign out everywhere".
  Blazor circuits revalidate it.

## Consequences

- An app token cannot open the admin, and the admin cookie is not sent to the host API.
- Works next to a host that uses JWT bearer as its default scheme, or Identity for app users.
- The host must persist Data Protection keys when it runs more than one instance.
- Admin single sign-on (OIDC) is not in 0.x. It can be added later as a second admin scheme.
