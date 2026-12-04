# 0004. Separate admin authentication scheme with MFA

- Status: ACCEPTED
- Date: 2026-12-04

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
Identity password hasher (`PasswordHasher<AdminAccount>` with its own options) for its own
`AdminAccount` type on `AdminKitDbContext`. Lockout and TOTP follow the Identity semantics with an
own replay-safe implementation: the Identity TOTP service gives no time step, so the replay check
below is not possible with it, and `UserManager` saves outside the AdminKit unit of work. It does
not use `UserManager`, `SignInManager`, the Identity UI or `IdentityDbContext`.

- **Static SSR sign-in pages.** A cookie sign-in needs an HTTP response, so it cannot run in a
  Blazor circuit. Login, TOTP, MFA enrollment, recovery code, setup token, invitation accept and
  sign-out are static server-rendered form posts (`[ExcludeFromInteractiveRouting]`,
  `<AntiforgeryToken/>`, plain `EditForm` and `InputText`).
- **The hub requires sign-in.** The Blazor hub endpoint requires the `AdminKit` policy, so the
  circuit's user always comes from the admin cookie.
- **MFA for every admin by default** (TOTP, QR code, hashed single-use recovery codes). A host can
  relax it to admins with sensitive permissions. MFA is a session property: an `amr` claim in the
  cookie. A sensitive permission is denied in a session without `mfa`, also after a role change
  in the same session.
- **TOTP replay.** A code is accepted only for a time step greater than the last accepted step,
  stored per admin. Identity's token provider does not do this, so AdminKit adds the check.
- Lockout after failed attempts; rate limit on sign-in; uniform error messages.
- **No open registration.** The first SuperAdmin comes from `admin-kit create-superadmin` (the
  password comes from standard input or an environment variable, never from an argument) or from
  a one-time setup token. Other admins come by invitation. `admin-kit unlock` clears a lockout,
  for example of the only SuperAdmin.
- The security stamp changes on a password, MFA or role change and on "sign out everywhere".
  Blazor circuits revalidate it.

## Consequences

- An app token cannot open the admin or its hub, and the admin cookie is not sent to the host
  API.
- Works next to a host that uses JWT bearer as its default scheme, or Identity for app users.
- The sign-in pages do not use MudBlazor inputs.
- The host must persist Data Protection keys when it runs more than one instance. Keeping them in
  schema `admin` is opt-in and needs key protection outside the database.
- Admin single sign-on (OIDC) is not in 0.x. It comes later as a separate package with a second
  admin scheme.
