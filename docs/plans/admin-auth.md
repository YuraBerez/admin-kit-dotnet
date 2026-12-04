# Implementation plan: admin authentication (#4)

- Issue: #4 (Admin authentication: login, MFA, lockout, first SuperAdmin)
- Status: round 3, after plan review round 2 (all round-1 findings fixed; round-2 findings
  1 🟠, 3 🟡 fixed in this text, no further review round). Decisions recorded (section 16).
  Spike not done yet (section 13).
- Fixed decisions: ADR-0001 to ADR-0010, `docs/architecture.md`, the core plan
  ([core-shell.md](core-shell.md)) and the permissions plan ([permissions.md](permissions.md)).
  This plan builds on the API that core PR 2 ("pipeline and auth") gives: the `AdminKit` cookie
  scheme and policy, `LoginPath = "/login"` relative to the branch path base, the
  `IAuthenticationFeature` step, `AdminAuthenticationState`, `IAdminContext` and the AdminKit
  `CircuitHandler`. It provides the seams that the permissions plan asks for. Where this plan adds
  a detail that the documents do not give, it says so.

## 1. Scope

| In #4 | Not in #4 (owner) |
|---|---|
| Tables `admins`, `admin_recovery_codes`, `admin_invitations`, `admin_tokens`; migration `Admins` | `roles`, `role_permissions`, `admin_roles` (#5). #4 adds the FK `admin_roles.admin_id → admins.id` if it merges after #5 (permissions plan Q7) |
| Password hashing, password policy, lockout, TOTP with replay protection, recovery codes | `IAdminAuthorization`, `[AdminPermission]`, the MFA rule in the evaluator (#5). #4 PR 2 replaces the hard-coded `AdminContext.IsMfaSession => false` of core PR 2 with a read of `amr` |
| Static SSR pages: login, TOTP, recovery code, MFA enrollment (SVG QR), step-up, setup token, invitation accept, password reset accept, sign-out, own profile | The access-denied page and the role picker (#5). #4 places the picker on its pages |
| Session: claims, `amr`, idle and absolute lifetime, security stamp validation of requests and circuits | The cookie scheme registration and the redirect to login (core PR 2). #4 PR 2 adds the 401 (no redirect) for `/_blazor` and non-GET requests |
| CLI: `create-superadmin`, `setup-token`, `unlock` (and Q3: `reset-password`, `reset-mfa`) | `admin-kit migrate` and the CLI parser (core PR 1) |
| Admin management: invite, revoke invite, list, detail, deactivate, reactivate, delete, unlock, reset password, reset MFA, sign out everywhere; last-SuperAdmin protection | Role assignment rules E1–E11 and `EnsureNotLastSuperAdminAsync` (#5). #4 calls them |
| Hardening: CSP with nonce, HSTS, other security headers, `RequireHost`, IP allowlist, forwarded headers warning, rate limit on sign-in; the hub `Origin` check (#4 PR 2, section 9) | — |
| Opt-in Data Protection key store in schema `admin` | Audit table and `IAdminAuditLog` (#6). #4 defines its audit actions and calls a hook (section 9) |
| ADR-0008 update: the QR package name | Public event types (#7). #4 defines the event shape |

Order: #4 PR 1 needs only core PR 1 (merged). #4 PR 2 needs core PR 2 (cookie scheme, branch).
#4 PR 4 needs core PR 3 (shell) and #5 PR 3 (assignment service, last-SuperAdmin check). #4 and
#5 run in parallel; section 15 gives the merge order.

## 2. Accounts and Identity core

ADR-0004 says AdminKit uses the Identity core services (password hasher, lockout, TOTP) for its
own `AdminAccount` type. This plan uses them as follows (detail; see Q1):

| Part | Source | Why |
|---|---|---|
| Password hash | `PasswordHasher<AdminAccount>` (shared framework), own instance with own `PasswordHasherOptions` (`IterationCount = 210_000`, PBKDF2-HMAC-SHA512, format V3) | The global `IOptions<PasswordHasherOptions>` belongs to the host (its Identity users). OWASP Password Storage Cheat Sheet value for PBKDF2-HMAC-SHA512. `SuccessRehashNeeded` rehashes at the next sign-in |
| Lockout | Own counters on `admins` (`access_failed_count`, `lockout_end`), same semantics as Identity `LockoutOptions` | `UserManager` saves through its store per call, outside `IAdminUnitOfWork`; it needs about ten store interfaces that AdminKit does not use |
| TOTP | Own RFC 6238 code (HMAC-SHA1, 6 digits, 30 s) and own Base32 | Identity's `Rfc6238AuthenticationService` and `Base32` are internal, and `AuthenticatorTokenProvider` gives no time step, so the replay check (ADR-0004) is not possible with it |
| `UserManager`, `SignInManager`, Identity UI, `IdentityDbContext` | Not used | ADR-0004 |

Argon2 or bcrypt need a package (ADR-0008). PBKDF2 from the shared framework is enough.

Internal services (all in `src/AdminKit/Auth/`):

```csharp
internal interface IAdminSignInService        // pages call it; no HttpContext inside
{
    Task<PasswordStepResult> CheckPasswordAsync(string email, string password, CancellationToken ct);
    Task<MfaStepResult> CheckTotpAsync(Guid adminId, string stamp, string code, CancellationToken ct);
    Task<MfaStepResult> CheckRecoveryCodeAsync(Guid adminId, string stamp, string code, CancellationToken ct);
    Task<EnrollmentStart> StartEnrollmentAsync(Guid adminId, string stamp, CancellationToken ct);
    Task<EnrollmentResult> ConfirmEnrollmentAsync(Guid adminId, string stamp, string code, CancellationToken ct);
}
internal interface IAdminAccountService       // profile, admin management, CLI
internal interface IAdminInvitationService
internal interface IAdminTokenService         // setup and password reset tokens
internal sealed class AdminSecurityStamp : IAdminSecurityStamp   // replaces the #5 no-op seam
```

Every write runs in `IAdminUnitOfWork.ExecuteAsync`. Time comes from `TimeProvider`.

## 3. Data model (migration `Admins`, schema `admin`)

| Table | Columns | Notes |
|---|---|---|
| `admins` | `id uuid PK` (v7), `email text`, `normalized_email text UNIQUE`, `display_name text`, `password_hash text`, `password_changed_at timestamptz`, `security_stamp text`, `totp_secret bytea NULL`, `totp_pending_secret bytea NULL`, `totp_last_time_step bigint NULL`, `mfa_enabled bool`, `pending_sign_in_hash bytea NULL`, `pending_sign_in_step text NULL`, `access_failed_count int`, `lockout_end timestamptz NULL`, `is_active bool`, `deactivated_at timestamptz NULL`, `created_at timestamptz`, `created_by text`, `last_sign_in_at timestamptz NULL`, `version int` (concurrency token) | `normalized_email` = trimmed, upper invariant. `security_stamp` = 32 random bytes, base64url. `created_by` is `text` (`system:cli`, `system:setup` or an admin ID, as `settings.updated_by`). `totp_pending_secret`: a new secret during enrollment, moved to `totp_secret` only on confirm (section 4). `pending_sign_in_*`: the single-use nonce of the current pending sign-in (section 4) |
| `admin_recovery_codes` | `id uuid PK`, `admin_id uuid FK admins ON DELETE CASCADE`, `code_hash bytea`, `created_at`, `used_at NULL` | Unique (`admin_id`, `code_hash`). 10 rows per set; a new set deletes the old rows |
| `admin_invitations` | `id uuid PK`, `email text`, `normalized_email text`, `role_ids uuid[]`, `token_hash bytea UNIQUE`, `created_at`, `expires_at`, `created_by uuid NULL FK admins ON DELETE SET NULL`, `accepted_at NULL`, `accepted_admin_id uuid NULL`, `revoked_at NULL`, `revoked_by text NULL` | Partial unique index on `normalized_email` where `accepted_at IS NULL AND revoked_at IS NULL`. A new invite for the same email revokes the open one |
| `admin_tokens` | `id uuid PK`, `purpose text CHECK (purpose IN ('setup','password_reset'))`, `admin_id uuid NULL FK admins ON DELETE CASCADE`, `token_hash bytea UNIQUE`, `created_at`, `created_by text`, `expires_at`, `used_at NULL` | `admin_id` is null for `setup`, set for `password_reset`. Replaces the `setup_tokens` table of the architecture (one table, one code path for single-use tokens) |
| `data_protection_keys` | `id int identity PK`, `friendly_name text NULL`, `xml text` | Created by the migration always; used only with the opt-in (section 8) |

Additions to `docs/architecture.md` (in PR 1): the new columns, `admin_tokens` instead of
`setup_tokens`, the hash formats below.

Secrets at rest:

| Secret | Form | Stored as |
|---|---|---|
| Password | user input | `PasswordHasher` V3 string |
| TOTP secret (live and pending) | 20 random bytes | `IDataProtector` (purpose `AdminKit.TotpSecret.v1`) output |
| Pending sign-in nonce | 32 random bytes | SHA-256 in `pending_sign_in_hash`; the plain value only in the protected pending cookie |
| Recovery code | 16 Base32 characters (80 bits), shown as `XXXX-XXXX-XXXX-XXXX` | SHA-256 of the normalized code (upper case, no `-` or spaces). 80 bits of entropy do not need a slow hash |
| Invitation, setup and reset tokens | 32 random bytes (`RandomNumberGenerator`), base64url | SHA-256 |

Lookups by hash use the unique index. Every comparison of a secret value in memory (TOTP code,
hash) uses `CryptographicOperations.FixedTimeEquals`.

## 4. Sign-in flows (static SSR)

All pages in this section are static SSR: `[ExcludeFromInteractiveRouting]`, plain `<form>` or
`EditForm` with `FormName`, `<AntiforgeryToken/>`, `InputText`, no MudBlazor inputs, no enhanced
form posts (a full POST and a 302, so the new cookie applies to the next request). They are open to
anonymous users (`[AllowAnonymous]`, allowed by the #5 page scanner for `AdminKit` assembly pages,
see Q12). All text is in `AdminKitStrings.resx`. Routes are relative to the admin prefix.

### Pending sign-in state

Between the password step and the MFA step the browser holds a pending cookie, not the `AdminKit`
cookie. So no request runs with a full admin principal before MFA (detail):

- Name `__Secure-AdminKit.Pending`, `HttpOnly`, `Secure`, `SameSite=Strict`, path = admin path base.
- Value: `ITimeLimitedDataProtector` (purpose `AdminKit.PendingSignIn.v1`, 10 minutes) over
  `{adminId, securityStamp, nonce, step, returnUrl}`. `step` is `mfa` or `enroll`.
- **Server-side nonce, single use.** The password step (also `/setup` and `/invite`) makes a
  32-byte nonce and writes `pending_sign_in_hash = SHA-256(nonce)` and `pending_sign_in_step =
  step` on the admin row. A newer password step replaces them, so only the latest pending sign-in
  of an admin is valid.
- Each MFA page checks: the page's own step equals the cookie `step` **and** the stored
  `pending_sign_in_step` (an `mfa` cookie cannot open `/login/enroll`, and the reverse); the
  admin is active; the stamp is equal; `SHA-256(nonce)` equals the stored hash
  (`FixedTimeEquals`). Else the cookie is deleted and the browser goes to `/login` with the generic
  message.
- The step that completes the sign-in clears both columns in the same `UPDATE` as its success
  write, with `WHERE pending_sign_in_hash = @hash`. Zero rows = the nonce was already used (a
  replayed cookie or a parallel request): failure. So a pending cookie works for one completed
  sign-in only, also within its 10 minutes. A failed code does not clear the nonce (the admin can
  try again, within the lockout).
- Not a second authentication scheme, so the core default-scheme rule (core plan section 4 step 4)
  does not change.
- The cookie is deleted on success, on sign-out and when it is not valid.

### Pages

| Route | Form | On success | On failure |
|---|---|---|---|
| `/login` | email, password | Admin has MFA: pending cookie (`mfa`), 302 `/login/mfa`. No MFA and `o.Mfa == Required`: pending cookie (`enroll`), 302 `/login/enroll`. No MFA and `SensitivePermissionsOnly`: full cookie, `amr=pwd`, 302 return URL | Generic message (see "Attempt reservation and lockout"); failure counts toward lockout |
| `/login/mfa` | 6-digit code; link to `/login/recovery` | Full cookie, `amr=pwd mfa`, 302 return URL | Generic code message; counts toward lockout; lockout → back to `/login` |
| `/login/recovery` | recovery code | Code marked used; full cookie `amr=pwd mfa`; a notice "N codes left" on the next page (TempData-free: a query flag). When the live TOTP secret cannot be decrypted (section 8): no full cookie yet, the pending step becomes `enroll`, 302 `/login/enroll` | As `/login/mfa` |
| `/login/enroll` | Shows the QR (SVG), the secret in groups of four, the issuer and account; field for the first code | Secret confirmed, `mfa_enabled = true`, stamp renewed, 10 recovery codes shown once on the same response (no redirect, `Cache-Control: no-store`), "Continue" link; full cookie `amr=pwd mfa` is set on this response | Code not valid: the same secret stays (from the row), the page shows again |
| `/step-up` | 6-digit code (full cookie, `amr=pwd`) | New cookie with `amr=pwd mfa`, same `auth_time` (the absolute limit does not restart), 302 return URL. Admin without MFA → `/profile/mfa` enrollment | As `/login/mfa` |
| `/setup` | setup token, email, display name, password, password again | SuperAdmin created (section 6), pending cookie (`enroll`), 302 `/login/enroll` | "This setup token is not valid." 404 when an active SuperAdmin exists |
| `/invite` | token (from the link, section 5), display name, password, password again; email shown read-only | Admin created with the invite roles, pending cookie (`enroll`) when MFA is required | "This invitation is no longer valid." |
| `/reset-password` | token (from the link), new password, again | Password set, stamp renewed, every session ends, 302 `/login` with a notice | "This link is no longer valid." |
| `/logout` | GET: a page with one "Sign out" button. POST: sign-out | Cookie and pending cookie deleted, 302 `/login` | — |

- Sign-out is POST only, with antiforgery. A GET never signs out (no cross-site sign-out by link).
- The return URL is a query value `ReturnUrl` (core cookie redirect). It goes into the pending
  cookie, not into hidden fields, so the MFA forms cannot change it.

### Enrollment

- `StartEnrollmentAsync` creates a new 20-byte secret in `totp_pending_secret` when that column is
  empty, and never touches `totp_secret`. A page reload shows the same pending secret. A
  re-enrollment always shows a new secret, never the live one (the old device can be
  compromised).
- `ConfirmEnrollmentAsync` checks the code against the pending secret, then in one unit of work:
  `totp_secret = totp_pending_secret`, `totp_pending_secret = NULL`, `totp_last_time_step = the
  accepted step`, `mfa_enabled = true`, a new recovery code set (old rows deleted), stamp renew.
  An abandoned enrollment leaves the live secret working; the pending secret is replaced at the
  next start.
- URI: `otpauth://totp/{issuer}:{email}?secret={base32}&issuer={issuer}&algorithm=SHA1&digits=6&period=30`,
  with `Uri.EscapeDataString` for issuer and email. `o.TotpIssuer` is required when MFA can be
  used (start check; no default from the host name, so a test issuer never reaches a real app).
- QR: `Net.Codecrete.QrCodeGenerator` (Q2), error correction M, `ToSvgString(border: 4)`. The
  SVG is rendered inline. It contains only `<svg>`, `<rect>` and `<path>` with `fill` attributes:
  no script, no style element, so the CSP does not change. A unit test checks that the output
  has no `<script`, `style=` or `on` attributes.
- Re-enrollment (own profile, or after a reset by another admin) uses the same page under
  `/profile/mfa` with the full cookie; it needs the current password and, when MFA was on, a
  current code. It renews the stamp, so other sessions end.

### Attempt reservation and lockout

The lockout check and the attempt count are one atomic statement **before** the verify. So a
parallel burst cannot run more verifies than the lockout allows (T16).

1. **Reserve.** Every password, TOTP and recovery code attempt for a known admin first runs:

   ```sql
   UPDATE admin.admins
   SET access_failed_count = CASE WHEN lockout_end IS NOT NULL THEN 1
                                  ELSE access_failed_count + 1 END,
       lockout_end = CASE WHEN (CASE WHEN lockout_end IS NOT NULL THEN 1
                                     ELSE access_failed_count + 1 END) >= @max
                          THEN @now + @duration ELSE NULL END
   WHERE id = @id AND (lockout_end IS NULL OR lockout_end <= @now)
   RETURNING password_hash, is_active, totp_secret, totp_last_time_step, security_stamp;
   ```

   An expired lockout starts a new count at 1. No row = locked: the request fails with the
   generic message.
2. **Verify** with the returned values. The password hasher always runs: against the returned
   hash, or against the fixed dummy hash when no row came back (locked) or the email is unknown.
   An inactive admin is verified too, then fails. So the time of a failure does not depend on the
   account state (R11 for what remains).
3. **Success write** in one statement that also resets the counter:
   - Password, when an MFA or enrollment step follows: writes the pending nonce (and the rehash
     when `SuccessRehashNeeded`) and does **not** reset the counter. Else a known password could
     be entered again and again to get new TOTP guesses. Only the step that completes the sign-in
     resets it.
   - Password, when it completes the sign-in (`SensitivePermissionsOnly`, admin without MFA):
     `access_failed_count = 0, lockout_end = NULL, last_sign_in_at` (and the rehash).
   - Enrollment confirm: the counter reset and the nonce clear, with the writes of section
     "Enrollment".
   - TOTP in a pending sign-in (`/login/mfa`): `UPDATE admin.admins SET totp_last_time_step =
     @step, access_failed_count = 0, lockout_end = NULL, pending_sign_in_hash = NULL,
     pending_sign_in_step = NULL, last_sign_in_at = @now WHERE id = @id AND (totp_last_time_step
     IS NULL OR totp_last_time_step < @step) AND pending_sign_in_hash = @nonceHash`. One row =
     accepted. Zero rows = a replay of the step or of the pending cookie (a parallel request took
     it).
   - TOTP with the full cookie (`/step-up`, the `/profile` code checks, the current-code check
     before a re-enrollment): a second statement without the nonce condition, which does not
     touch the pending columns or `last_sign_in_at`: `UPDATE admin.admins SET
     totp_last_time_step = @step, access_failed_count = 0, lockout_end = NULL WHERE id = @id AND
     (totp_last_time_step IS NULL OR totp_last_time_step < @step)`. The replay rule is the same.
     A pending sign-in of the same admin in another browser stays valid.
   - Recovery code: `UPDATE admin.admin_recovery_codes SET used_at = @now WHERE admin_id = @id
     AND code_hash = @hash AND used_at IS NULL`. One row = accepted; then the counter reset and
     the nonce clear as for TOTP, in the same unit of work.
4. A failure leaves the reserved count. The counter of a success resets also the attempts that
   other parallel requests reserved; at most `MaxFailedAttempts` verifies run per lockout window.

Rules:

- Defaults: 5 attempts → locked for 15 minutes (`o.SignIn.MaxFailedAttempts`,
  `o.SignIn.LockoutDuration`). Password, TOTP and recovery code share one counter. The lockout
  applies to every admin, the SuperAdmin too (decision Q6).
- During a lockout no verify runs against the real values, and the failure does not extend the
  lockout.
- Generic messages: login "The email or password is not correct, or this account cannot sign in
  now."; MFA "The code is not correct." The same text for an unknown email, a wrong password, a
  locked or deactivated account.
- The dummy hash is made once at start with the same hasher options.

### TOTP check

- Steps accepted: `current − 1`, `current`, `current + 1` (30 s each), and only a step greater than
  `totp_last_time_step`. The step is found in memory after the reservation; the success write of
  step 3 above makes the replay check atomic, so two parallel posts of one code give one success.
- Input is normalized (spaces removed). Not exactly 6 digits still counts as a reserved attempt,
  without a crypto check.
- The secret is decrypted after the reservation. A `CryptographicException` (keys lost, section 8)
  gives the generic code message with the recovery code link, never a 500, and a log error
  `TotpSecretUnreadable` with the admin ID. The recovery code page then leads to a new enrollment.

### Rate limit on sign-in

- An internal middleware in the branch (step 3 hook of core PR 2, after the allowlist) with a
  `PartitionedRateLimiter<HttpContext>` from `System.Threading.RateLimiting` (shared framework).
  It does not call `AddRateLimiter`, so the host's own rate limiter options do not change.
- It applies to `POST` of `/login`, `/login/mfa`, `/login/recovery`, `/step-up`, `/setup`,
  `/invite` and `/reset-password`.
- **Per IP:** partition `RemoteIpAddress` (an IPv6 address is reduced to its /64). Fixed window,
  10 requests per minute per partition (`o.SignIn.RateLimitPerMinute`), no queue.
- **Per account:** the attempt reservation above (5 per 15 minutes per admin).
- **No global limit** (decision Q6): a global limit lets a flood from many addresses block every
  sign-in. Many addresses against one account stop at the per-account lockout; many accounts
  from many addresses cost one indexed `UPDATE` plus one hash per attempt (R12).
- Rejected: 429 with the static "Too many attempts. Wait a minute and try again." page and
  `Retry-After`. No database work for a rejected request.

### Return URL

`AdminReturnUrl.Resolve(string? value, PathString adminBase)` (internal, unit tested): the value is
used only when it is a relative path that starts with `{adminBase}/` (or equals `adminBase`), has
no `//`, no `\`, no control characters, no scheme, and does not contain `/../` after one
percent-decode. Else the dashboard (`{adminBase}/`). The 302 never goes outside the admin path.

## 5. Invitations and links

- Only `admins.manage` (SuperAdmin only, sensitive; permissions plan Q1). Page
  `/admins/invite`: email, role picker (#5). The service calls
  `IAdminRoleAssignmentService.EnsureCanAssignAsync` at create.
- No email is sent in 0.x (Q10). The page shows the link once, with a "Copy" button and the expiry.
  Default lifetime 72 hours (`o.Invitations.Lifetime`, 1 hour to 14 days).
- **Token in the URL fragment** (Q4): `https://host/admin/invite#t=<token>`. A fragment is not sent
  to the server, so the token does not reach access logs, the hosting "Request starting" log
  line, proxies or a `Referer`. A small static script (`_content/AdminKit/adminkit-token.js`,
  allowed by `script-src 'self'`) copies `t` into the hidden field and removes the fragment with
  `history.replaceState`. Without JavaScript the page shows a field to paste the token. `/setup`
  always uses the field (the CLI prints the token and the URL separately).
- **Two-step form** (decision Q4). The server does not see the fragment on GET, so it cannot show
  the invite email at once:
  1. `GET /invite` renders only the token form (hidden field filled by the script, or the paste
     field). The script submits it once.
  2. `POST /invite` with the token only: the service looks the invite up (no write). Not valid →
     the uniform message. Valid → the response renders the second form: email read-only, display
     name, password, password again, and the token in a hidden field.
  3. `POST /invite` with the full form: the accept below. A token that became not valid between
     step 2 and 3 gives the uniform message.
  Both POSTs are rate limited and need antiforgery. `/reset-password` works the same way (step 2
  shows the admin's email read-only).
- **Accept** in one unit of work:
  1. Find the invite by token hash, with `FOR UPDATE`. Not found, expired, revoked or accepted:
     the uniform message.
  2. `EnsureInviterCanAssignAsync(created_by, role_ids)` (#5): the inviter is active, holds
     `admins.manage` and can still give every role. A deleted inviter (`created_by` null) fails.
  3. No active or inactive admin with the same normalized email. Else the uniform message.
  4. Check the password policy (errors here are specific: they are about the new password).
  5. Insert the admin, insert `admin_roles`, set `accepted_at` and `accepted_admin_id`, audit.
  The `FOR UPDATE` makes a second parallel accept wait and then see `accepted_at`.
- Revoke: `/admins` shows open invites with "Revoke". Revoke sets `revoked_at`.
- Expired invites stay as rows (audit). A cleanup is not in 0.1.

**Password reset by another admin.** No self-service "forgot password" in 0.x (no email). A
SuperAdmin opens `/admins/{id}` → "Reset password": creates an `admin_tokens` row
(`password_reset`, 24 hours, `o.Invitations.PasswordResetLifetime`), revokes earlier open reset
tokens of that admin, renews the stamp (the old sessions end now), and shows the link once. The
target sets a new password at `/reset-password`; MFA stays. "Reset MFA" is a separate action:
it clears `totp_secret`, `totp_pending_secret`, `totp_last_time_step`, `mfa_enabled` and the
recovery codes, renews the stamp; the next sign-in goes to enrollment.

## 6. First SuperAdmin and CLI

Commands extend the core CLI parser. Exit codes as in the core plan (0, 1, 2). Every command uses
the system actor `system:cli` for audit.

| Command | Behavior |
|---|---|
| `admin-kit create-superadmin --email <e> [--display-name <n>]` | Password from the environment variable `ADMINKIT_SUPERADMIN_PASSWORD` when set; else from standard input: with a terminal, a prompt without echo (`Console.ReadKey(intercept: true)`) twice; with redirected input, one line. Any `--password` argument (or an unknown argument) gives exit code 2 and no database work. Fails with 1 when the email exists or the password fails the policy. Creates an active admin with the SuperAdmin role, `mfa_enabled = false`. MFA enrollment happens at the first sign-in. Allowed when a SuperAdmin already exists (decision Q7); audited as `admins.create` with source `cli` |
| `admin-kit setup-token [--expires 30m]` | Only when no active SuperAdmin exists (else exit 1). Range 5 minutes to 24 hours. Marks earlier unused setup tokens as used, inserts a new one, prints the token and the `/setup` path on standard output only. Never logged |
| `admin-kit unlock --email <e>` | Sets `access_failed_count = 0`, `lockout_end = null`. Does not change the stamp |
| `admin-kit reset-mfa --email <e>` (decision Q3) | As "Reset MFA" in section 5, stamp renew, audit `admins.mfa.reset` by `system:cli`. The way back in for the only SuperAdmin that lost the authenticator and the recovery codes |
| `admin-kit reset-password --email <e>` (decision Q3) | New password from the environment variable `ADMINKIT_RESET_PASSWORD` or standard input (as `create-superadmin`; never an argument), stamp renew, lockout cleared, audit `admins.password.reset` by `system:cli` |

`/setup` accepts a token only when no active SuperAdmin exists at the moment of the POST (checked
in the unit of work with the #5 `roles` row lock), then marks the token used in the same
transaction (`UPDATE ... SET used_at = now() WHERE id = @id AND used_at IS NULL`, one row or the
uniform message). With an active SuperAdmin, `GET /setup` and `POST /setup` return 404.

## 7. Session

### Cookie and claims

The core plan registers the `AdminKit` scheme. #4 sets the rest of its options:

| Option | Value |
|---|---|
| `ExpireTimeSpan` | `o.Session.IdleTimeout`, default 30 minutes (5 minutes to 12 hours) |
| `SlidingExpiration` | true (renewed after half of the time, the framework rule) |
| Absolute limit | `o.Session.AbsoluteTimeout`, default 8 hours (≥ idle, ≤ 7 days). Claim `adminkit:auth_time` (Unix seconds) set at sign-in; `OnValidatePrincipal` rejects the ticket when `now − auth_time` is more. `IssuedUtc` is not used, because sliding renewal changes it |
| `IsPersistent` | false: a browser session cookie. No "remember me" |
| `OnValidatePrincipal` | section "Validation" |
| `OnRedirectToLogin`, `OnRedirectToAccessDenied` | #4 PR 2 (core PR 2 at 9dfb875 always redirects): requests under `/_blazor` (hub, negotiate), the keep-alive endpoint and every non-GET/HEAD request get 401 (403 for access denied) with no `Location`. Other requests keep the 302 to login |

Claims: `ClaimTypes.NameIdentifier` (admin ID), `ClaimTypes.Name` (display name),
`ClaimTypes.Email`, `adminkit:stamp` (security stamp), `adminkit:auth_time`, and one `amr` claim
per value (`pwd`; `mfa` after a TOTP or recovery code). No permission or role claims
(architecture, auth flow step 4).

`IAdminContext.IsMfaSession`: core PR 2 hard-codes `false` (`AdminContext.IsMfaSession => false`
at 9dfb875). #4 PR 2 changes it to "the principal of `AdminAuthenticationState` has an `amr`
claim with value `mfa`", in requests and circuits, with unit tests for both.

### Validation

`OnValidatePrincipal` (every request with the cookie):

1. `auth_time` older than the absolute limit → reject.
2. `o.Mfa == Required` and no `mfa` in `amr` → reject (a policy change from
   `SensitivePermissionsOnly` ends the old sessions).
3. When the last check is older than `o.Session.SecurityStampValidationInterval` (default 1 minute,
   0 to 30 minutes; the time of the last check is in the ticket properties, so the check runs at
   most once per interval per cookie): load `security_stamp`, `is_active` for the admin
   (`AsNoTracking`, one indexed query). Missing admin, inactive, or another stamp → reject.
   Pass → `ShouldRenew = true` with the new check time.
4. Reject = `RejectPrincipal()` and `SignOutAsync("AdminKit")`; the next page request goes to
   login.

Circuits: the AdminKit `CircuitHandler` starts a timer per circuit with the same interval
(`TimeProvider.CreateTimer`). It runs step 1 to 3 against the principal of
`AdminAuthenticationState`. On reject it marks the scoped `AdminAuthenticationState` as signed out
(so `IAdminContext.Actor` becomes `Anonymous` and every `IAdminAuthorization` check gives
`NotSignedIn`) and raises an internal event. `AdminLayout` then calls
`NavigationManager.NavigateTo("login", forceLoad: true)`. A circuit without a layout still cannot
act, because every check now fails. Spike A2.

### Idle limit and renewal in circuits

Sliding renewal of the cookie runs only on HTTP requests, and a circuit sends none. Mechanism:

- **Activity.** The AdminKit `CircuitHandler` overrides `CreateInboundActivityHandler` and
  stores the time of the last inbound activity (UI event, JS interop call) of the circuit. A
  render or a server push is not activity.
- **Idle end in the circuit.** The circuit timer (above) also rejects when
  `now − lastInboundActivity > IdleTimeout`, with the same sign-out path. So an open tab with no
  use ends at the idle limit, as a cookie would.
- **Cookie renewal (keep-alive).** `AdminLayout` loads a small module
  `_content/AdminKit/adminkit-session.js` (`script-src 'self'`). Every `IdleTimeout / 3` the
  layout asks the circuit whether there was inbound activity since the last keep-alive; only
  then it calls the module, which sends a same-origin
  `fetch("_session/keepalive", { credentials: "same-origin", cache: "no-store" })`. The endpoint
  `GET {prefix}/_session/keepalive` is mapped in the branch with the `AdminKit` policy and
  `.ExcludeFromDescription()`, and returns 204. The cookie handler runs `OnValidatePrincipal` on
  it. **On this path `OnValidatePrincipal` always sets `ShouldRenew = true`** after steps 1 and 2
  pass (and step 3 when it is due), so a new cookie with a full `IdleTimeout` is issued on every
  keep-alive. It does not depend on the stamp interval or on the framework's half-lifetime rule.
  The absolute limit still applies: the claim `adminkit:auth_time` is copied unchanged, and step 1
  rejects the ticket after `AbsoluteTimeout`. So the cookie stays valid while the admin works only
  in interactive pages, also with `SecurityStampValidationInterval` longer than `IdleTimeout`. A
  401 from it makes the layout navigate to login with a full load.
- No server-side last-activity column: the circuit holds the activity time, the cookie holds the
  idle limit.
- The keep-alive is not activity of its own (it is sent only after real activity), so it cannot
  keep an unused tab signed in.

### Revocation (security stamp renew)

`IAdminSecurityStamp.RenewAsync(adminId)` writes a new stamp in the active unit of work. Called
on: password change or reset, MFA enrollment or reset, recovery code set regenerate, role
assignment change (#5 calls it), deactivate, "sign out everywhere". Effect on other sessions and
circuits: at the next check, at most one interval later.

When an admin changes the own password or MFA, the request that made the change signs in again
with the new stamp (same `auth_time`), so only the other sessions end.

Delete removes the row; the next check finds no admin.

## 8. Admin management, profile and Data Protection keys

### Pages (interactive, MudBlazor; they do not sign the current admin in or out)

| Route | Attribute | Content |
|---|---|---|
| `/admins` | `[AdminPermission("admins.manage")]` | Table: name, email, roles, MFA, status (active, locked, deactivated), last sign-in. Open invites with expiry and "Revoke". "Invite admin" |
| `/admins/invite` | `[AdminPermission("admins.manage")]` | Email, role picker (#5); shows the link once |
| `/admins/{id:guid}` | `[AdminPermission("admins.manage")]` | Role picker (#5 `SetRolesAsync`), deactivate, reactivate, delete, unlock, reset password, reset MFA, sign out everywhere. Each with a confirmation dialog |
| `/profile` | `[AdminAnyAdmin]` (#5) | Static SSR forms (they change the cookie): display name, change password (current + new), MFA enrollment or re-enrollment (`/profile/mfa`), regenerate recovery codes (needs a current code), sign out everywhere |

Rules (in the service, inside the unit of work, after `EnsurePermissionAsync("admins.manage")`):

| # | Rule |
|---|---|
| A1 | Deactivate and delete call `EnsureNotLastSuperAdminAsync` (#5, row lock on the SuperAdmin role) before the write, in the same transaction |
| A2 | An admin cannot deactivate or delete the own account (another SuperAdmin does it); the UI hides the buttons, the service refuses |
| A3 | The target admin's effective set must be a subset of the caller's (#5 rule E7) for every action on another admin. With SuperAdmin-only `admins.manage` in 0.1, this always passes; it is still tested |
| A4 | Deactivate: `is_active = false`, `deactivated_at`, stamp renew. Reactivate: `is_active = true`, stamp renew, lockout cleared |
| A5 | Delete: row deleted (recovery codes, tokens, `admin_roles` cascade; invitations keep a null `created_by`). Audit entries keep `actor_id` and `actor_name` (copy, no FK) |
| A6 | Stale `version` → "The admin was changed by another admin. Reload." |

### Password policy

`o.Password.MinLength`, default 12 (8 to 64); maximum 128 characters (longer input is a validation
error, not truncated); no composition rules; not equal to the email or the display name (case
insensitive); not in a short built-in list of common passwords (embedded resource, about 1,000
entries). NIST SP 800-63B style. A host hook for a breached-password service is not in 0.1 (Q11).

### Data Protection keys in schema `admin` (opt-in)

- `o.StoreDataProtectionKeysInAdminSchema()` registers an internal
  `IConfigureOptions<KeyManagementOptions>` that sets `XmlRepository` to an own
  `AdminKitXmlRepository` (sync `GetAllElements` and `StoreElement` on a data source connection,
  no unit of work, table `data_protection_keys`). No extra package (ADR-0008).
- The key ring is the application's key ring: the host's own cookies and antiforgery tokens use
  it too (Q9). The guide says so.
- Start check: with the option on and `KeyManagementOptions.XmlEncryptor` null after
  configuration → warning "Data Protection keys are stored in schema admin without encryption at
  rest. Call ProtectKeysWith... ." (T17). Not an error: a host can protect them in another way.
- Key loss (keys deleted or not shared between instances): cookies, pending cookies and the TOTP
  secrets cannot be decrypted. Admins sign in with the password and a recovery code (hashed, not
  encrypted), then enroll again (R4).

### Key persistence start check (every host)

With the default key ring, a container loses its keys at each redeploy, and with them every TOTP
secret. So a start check (hosted service, after options) looks at
`IOptions<KeyManagementOptions>.Value.XmlRepository`:

| State | Development | Other environments |
|---|---|---|
| `XmlRepository` set (file system, the admin schema option, a cloud store) | — | — |
| Not set, on Azure App Service with app storage (`WEBSITE_INSTANCE_ID` set and `WEBSITES_ENABLE_APP_SERVICE_STORAGE` not `false`): the default repository is the shared `%HOME%` key directory | Information | Information |
| Not set (the default repository is chosen at run time, can be in memory or in a container layer), or the `IDataProtectionProvider` is `EphemeralDataProtectionProvider` | Warning | Start fails with `OptionsValidationException`: "Data Protection keys are not persisted. TOTP secrets and admin cookies will not survive a restart. Call PersistKeysTo... or StoreDataProtectionKeysInAdminSchema(), or set AllowUnpersistedDataProtectionKeys." |

- `o.AllowUnpersistedDataProtectionKeys = true` (opt-out) turns the error into the warning, for a
  host that persists keys in a way the check cannot see.
- **Hosts where the check cannot see the persistence** (the guide, #10, lists them with the
  opt-out):
  - IIS: the default repository is the app pool user profile or the registry, with
    `XmlRepository` null. It persists only when the app pool loads the user profile or the
    registry hive was provisioned; else the keys are in memory. The check cannot tell these
    apart, so IIS hosts set the opt-out after they check the profile setting, or call
    `PersistKeysToFileSystem`.
  - A mounted volume as the default key directory (`~/.aspnet/DataProtection-Keys` in a
    container): opt-out, or call `PersistKeysToFileSystem` with the mount path.
  - Azure App Service is detected (row above). A custom container on App Service without app
    storage is not, and gets the error.
- The check runs in both MFA policies (MFA can be used in both).

**Decrypt failure is never a 500.** Every `Unprotect` of AdminKit (TOTP secret, pending cookie)
catches `CryptographicException`:

- TOTP secret: section 4 "TOTP check" (generic message, recovery code link, log error), then a
  new enrollment after the recovery code. The unreadable `totp_secret` is replaced at confirm.
- Pending cookie: treated as not valid (`/login`).
- Admin cookie: the cookie handler already treats it as no ticket (redirect to login).
- No recovery codes left and the secret unreadable: the page tells the admin to ask another
  SuperAdmin for "Reset MFA", or to run `admin-kit reset-mfa`.

## 9. Hardening

### Headers (branch step 3 of core PR 2)

| Header | Value | Where |
|---|---|---|
| `Content-Security-Policy` | The architecture policy, nonce per request (16 random bytes, base64) | Every HTML response of the branch |
| `Strict-Transport-Security` | `max-age=31536000` (no `includeSubDomains`, no `preload`) | HTTPS requests, not for `localhost`, `127.0.0.1`, `::1`; `o.Hsts = false` turns it off. Never replaces a `Strict-Transport-Security` header that the host already set (for example from `UseHsts`); checked in `OnStarting` (decision Q8) |
| `X-Content-Type-Options` | `nosniff` | All |
| `Referrer-Policy` | `no-referrer` | All |
| `X-Frame-Options` | `DENY` (older browsers; `frame-ancestors` covers the rest) | HTML |
| `Cache-Control` | `no-store` | Every HTML response of the branch (pages show personal data and one-time secrets) |
| `Permissions-Policy` | `camera=(), microphone=(), geolocation=()` | HTML |

- The nonce is in a scoped internal `AdminCspNonce`. `AdminApp` passes it to `<ImportMap>` and to
  the `<script>` tags it renders. Spike A3 checks that nothing else in the Blazor Web App output
  needs an inline script.
- The headers are set with `Response.OnStarting`, so a page or an error response gets them too.
- A host header middleware before `MapAdminKit` can add its own CSP; two CSP headers both apply
  (the stricter result). The guide says so.

### Host and IP allowlist

- `o.RequireHost("admin.example.com", ...)`: a request with another `Host` gets 404 from the
  branch (before authentication). Matching as `HostString` with the port rules of
  `RequireHost` endpoint metadata.
- `o.AllowNetworks("10.0.0.0/8", "2001:db8::/32", ...)`: parsed with `System.Net.IPNetwork` at
  start (not valid → options error). A `RemoteIpAddress` outside every network gets 404. An
  IPv4-mapped IPv6 address is mapped to IPv4 first.
- AdminKit reads only `Connection.RemoteIpAddress` (architecture). Start check: when an allowlist
  is set and `ForwardedHeadersOptions` has `ForwardedFor` on and empty known proxies and known
  networks (trust all), log a warning (T12). The check reads the options; it cannot see a
  `UseForwardedHeaders(new ForwardedHeadersOptions{...})` with inline options, the guide says so.

### Antiforgery and CSRF

- `UseAntiforgery()` is in the branch (core). Every SSR form has `<AntiforgeryToken/>`, and every
  POST without a valid token gets 400. Sign-out and every profile action are POSTs.
- The `AdminKit` and the pending cookies are `SameSite=Strict`: a cross-site POST does not send them.
- **Hub `Origin` check (T4), #4 PR 2.** Core PR 2 (9dfb875) has none, and a real sign-in starts
  in #4 PR 2. An internal branch middleware before authentication checks the requests under
  `/_blazor`. "Own origin" = the request's own scheme, host and port.

  | Request | Rule |
  |---|---|
  | WebSocket upgrade, and every non-GET/HEAD request (negotiate POST, long-polling send POST) | `Origin` must be present and equal the own origin. Missing, `null` or another origin → 403. Browsers send `Origin` on these |
  | GET/HEAD (long-polling poll, server-sent events) with `Origin` | It must equal the own origin, else 403 |
  | GET/HEAD without `Origin` | Browsers do not send `Origin` on a same-origin GET, so it is allowed, unless `Sec-Fetch-Site` is present and not `same-origin` → 403 |

  So the long-polling and server-sent events fallbacks (WebSockets blocked by a proxy) keep
  working. `SameSite=Strict` alone does not stop a same-site page on another origin (for example
  `https://app.example.com` against `https://admin.example.com`), because it is not cross-site.
  A GET without `Origin` and without `Sec-Fetch-Site` from such a page is still possible in an old
  browser; it can only poll an existing connection whose ID it does not know.

## 10. Audit and events

#6 owns `IAdminAuditLog`. #4 calls an internal hook (`IAdminAuthAuditHook`, no-op until #6, as the
#5 role hook) inside the same unit of work as the change. Secrets never go into an entry: no
password, hash, TOTP code or secret, recovery code or token. An entry for a token has the
token row ID only.

| Action | Outcome | Actor | Target |
|---|---|---|---|
| `auth.sign_in` | `succeeded` (with `amr`) / `failed` (reason: `password`, `locked_out`, `inactive`) | admin / `Anonymous` with target | admin |
| `auth.mfa` | `succeeded` / `failed` (`totp`, `replay`, `recovery_code`) | admin | admin |
| `auth.recovery_code.used` | `succeeded` (codes left) | admin | admin |
| `auth.locked_out` | `succeeded` | `Anonymous` | admin |
| `auth.sign_out` | `succeeded` | admin | admin |
| `auth.step_up` | `succeeded` / `failed` | admin | admin |
| `admins.create` | `succeeded` (source: `cli`, `setup`, `invite`) | `system:cli`, `system:setup`, the inviter ID in `reason` | admin |
| `admins.invite.create` / `.revoke` / `.accept` | `succeeded` / `failed` (accept) | admin / `Anonymous` | invitation |
| `admins.deactivate` / `.reactivate` / `.delete` / `.unlock` | `succeeded` | admin or `system:cli` | admin |
| `admins.password.change` / `.reset_link` / `.reset` | `succeeded` | admin, `system:cli` | admin |
| `admins.mfa.enroll` / `.reset` / `.recovery_codes` | `succeeded` | admin, `system:cli` | admin |
| `admins.sign_out_everywhere` | `succeeded` | admin | admin |
| `setup.token.create` / `setup.complete` | `succeeded` | `system:cli` / `system:setup` | token / admin |

- A failed sign-in for an unknown email and a rate-limited request are **logged** (warning, with
  IP), not audited: they have no target, and an attacker controls their volume. Failures for a
  known admin are audited; the lockout bounds them. These warnings are rate limited in the log:
  at most one line per IP per minute plus a counter in the next line (R12).
- `TotpSecretUnreadable` and a failed `Unprotect` of a pending cookie are logged (error /
  warning), not audited.
- Email in a log line is masked (`o***@example.com`).
- Events for #7 (published after the commit): `AdminCreated(Guid AdminId, string Source)`,
  `AdminDeactivated(Guid AdminId)`, `AdminDeleted(Guid AdminId)`, `AdminLockedOut(Guid AdminId)`.
  #7 makes them public `IAdminEvent` types.

## 11. Public API

Every member gets XML docs and a `PublicAPI.Unshipped.txt` line. `AdminKit.Abstractions` gets
nothing new: `IAdminContext.IsMfaSession` already exists (#4 changes only its implementation).

```csharp
namespace AdminKit;

public enum AdminMfaPolicy { Required = 0, SensitivePermissionsOnly = 1 }

public sealed class AdminKitOptions   // additions
{
    public AdminMfaPolicy Mfa { get; set; }                       // default Required
    public string? TotpIssuer { get; set; }                       // required (start check)
    public AdminSessionOptions Session { get; }
    public AdminSignInOptions SignIn { get; }
    public AdminPasswordOptions Password { get; }
    public AdminInvitationOptions Invitations { get; }
    public bool Hsts { get; set; }                                // default true
    public bool AllowUnpersistedDataProtectionKeys { get; set; }  // default false (section 8)
    public AdminKitOptions RequireHost(params string[] hosts);
    public AdminKitOptions AllowNetworks(params string[] cidrs);
    public AdminKitOptions StoreDataProtectionKeysInAdminSchema();
}

public sealed class AdminSessionOptions
{
    public TimeSpan IdleTimeout { get; set; }                     // 30 min
    public TimeSpan AbsoluteTimeout { get; set; }                 // 8 h
    public TimeSpan SecurityStampValidationInterval { get; set; } // 1 min
}
public sealed class AdminSignInOptions
{
    public int MaxFailedAttempts { get; set; }                    // 5 (3–20)
    public TimeSpan LockoutDuration { get; set; }                 // 15 min (1 min–24 h)
    public int RateLimitPerMinute { get; set; }                   // 10 per IP (3–100)
}
public sealed class AdminPasswordOptions { public int MinLength { get; set; } }   // 12 (8–64)
public sealed class AdminInvitationOptions
{
    public TimeSpan Lifetime { get; set; }                        // 72 h (1 h–14 d)
    public TimeSpan PasswordResetLifetime { get; set; }           // 24 h (15 min–7 d)
}
```

- Ranges are checked by the core options validator (start and CLI).
- Not public: the pages, services, the hook, claim type names, the CLI command classes, the QR
  renderer, the keep-alive endpoint and the two scripts. CLI command names and arguments are
  documented (guide, #10) but are not .NET API.
- Every page component is a public type because of the `.razor` rule (core plan Q3 (a)):
  `AdminKit.Shell`, `[EditorBrowsable(Never)]`, not a contract.

## 12. Tests

Unit tests use `FakeTimeProvider`. Integration tests use the core test host and a real sign-in
through `HttpClient` (the form is fetched, the antiforgery token parsed, the POST sent). The
core test cookie helper stays for tests of other features. Tests that count verifies use an
internal counting wrapper around the password hasher and the TOTP verifier (test DI only).

### Unit (`tests/AdminKit.Tests`)

- TOTP: RFC 6238 Appendix B SHA-1 vectors (times 59, 1111111109, 1111111111, 1234567890,
  2000000000, 20000000000; last 6 digits); window ±1; step ≤ last accepted is refused; Base32
  round trip and RFC 4648 vectors.
- `otpauth` URI: issuer and email with `:`, `@`, `+`, space, non-ASCII.
- QR SVG: the module matrix of a known input from the package, and the SVG has no script, style
  or event attributes.
- Recovery codes: format, normalize (`abcd efgh-...`), hash.
- Tokens and nonces: 32 bytes, base64url, hash; comparison through `FixedTimeEquals`.
- Password policy: length 7/8/12/128/129 with the defaults and with `MinLength`; email and name
  equal; common list; Unicode (length in text elements, NFC normalized before hashing).
- Return URL table: `null`, `/admin`, `/admin/`, `/admin/users?x=1` (kept);
  `//evil.example`, `/\evil.example`, `/admin/..%2F..%2Fx`, `https://evil.example`,
  `javascript:alert(1)`, `/other`, `/administrator`, `/admin%2F%2Fevil`, a control character
  (all → dashboard); with a host path base `/app`.
- Options validation: every range, `TotpIssuer` missing, a CIDR not valid.
- Session validation: absolute limit, `Required` without `mfa`, interval skip, stamp change.
- Circuit session: idle end from the last inbound activity (fake time); the keep-alive decision
  (activity since the last keep-alive → send; none → do not send).
- `AdminContext.IsMfaSession`: `amr` `mfa` → true; `pwd` only, no principal, a host principal →
  false; in a request and in a circuit.
- HSTS writer: sets the header on HTTPS; keeps a header that is already there; not on localhost.
- Key persistence check: the table of section 8 for Development and Production, with and without
  `AllowUnpersistedDataProtectionKeys`.

### Integration (`tests/AdminKit.IntegrationTests`)

Happy paths: CLI `create-superadmin` → login → enrollment (QR on the page, code from the secret in
the page) → recovery codes shown → dashboard with `amr=pwd mfa`; second sign-in with TOTP;
invitation create → two-step accept → enrollment; `SensitivePermissionsOnly` → `amr=pwd`,
sensitive page → step-up → `amr=pwd mfa`; sign-out.

Attack and failure cases:

| Case | Expected |
|---|---|
| Wrong password, unknown email, deactivated admin, locked admin with correct password | The same status, page and message; every case runs the hasher exactly once (counter) |
| Credential stuffing: 5 wrong passwords | 6th with the correct password fails; after `LockoutDuration` (fake time) it works; `unlock` CLI clears it earlier |
| Mixed failures: 3 wrong passwords + 2 wrong TOTP codes | Locked |
| **Parallel burst, TOTP:** 50 concurrent wrong codes with one valid pending cookie (rate limit off in the test) | At most `MaxFailedAttempts` TOTP verifies run (counter); the rest fail without a verify; the account is locked |
| **Parallel burst, password and recovery code:** the same with 50 wrong passwords, 50 wrong recovery codes | At most `MaxFailedAttempts` verifies each |
| A known password entered again after 4 wrong TOTP codes | The counter is not reset; the 5th wrong code locks |
| Rate limit: 11 POSTs to `/login` in a minute from one IP | 11th gets 429 with `Retry-After`; another IP is not limited; GET not limited |
| Many IPs, one account each, wrong passwords | No 429 for a new IP; sign-in of a real admin from its own IP still works (no global limit) |
| TOTP replay: the same valid code twice | Second refused, audit `auth.mfa` `replay` |
| TOTP replay in parallel: two POSTs with one code | One success, one failure |
| An older step after a newer one was accepted | Refused |
| Recovery code used twice, and twice in parallel | One success |
| Pending cookie: tampered, expired (10 min), from before a stamp change | `/login` with the generic message |
| Pending cookie reused after a completed sign-in (copy saved before the TOTP POST) | Refused: the stored nonce was cleared |
| Two pending sign-ins of one admin (two browsers) | Only the later cookie works |
| Pending cookie of step `mfa` on `/login/enroll`, and of step `enroll` on `/login/mfa` | `/login` with the generic message |
| Pending cookie alone on an admin page or the hub | 302 to login / 401 (it is not an `AdminKit` cookie) |
| Re-enrollment abandoned after the new QR was shown | The old secret still signs in; the new secret is refused |
| Re-enrollment confirmed | The new secret signs in; the old one is refused; new recovery codes; other sessions end |
| TOTP secret encrypted with a key that is not in the key ring | MFA page with the generic message and the recovery code link (no 500); recovery code → enrollment → signed in |
| Invite token reuse, expired, revoked, wrong token, token of another invite (first and second POST) | Uniform message, no admin created |
| Invite: token valid at the first POST, revoked before the second | Uniform message |
| Parallel accept of one invite | One admin, one success |
| Inviter deactivated or lost `admins.manage` before accept (#5 seam) | Uniform message |
| Invite for an email that is an admin | Error to the SuperAdmin at create; uniform message at accept if the admin was created later |
| Setup token reuse, expired, when an active SuperAdmin exists (404), two parallel POSTs | At most one SuperAdmin |
| CSRF: POST to `/login`, `/logout`, `/profile` without a token, with a token from another browser session | 400 |
| Sign-out by GET | No sign-out |
| Hub `Origin`: negotiate and WebSocket with a valid cookie and `Origin` missing, `null`, `https://app.example.com` (same site, other origin), another port | 403; with the own origin 200 |
| Hub `Origin`, GET: poll without `Origin`; without `Origin` and `Sec-Fetch-Site: same-site`; with `Sec-Fetch-Site: same-origin`; with another `Origin` | 200 / 403 / 200 / 403 |
| Long polling: a circuit with `transport = LongPolling` only (WebSockets off in the test client), real `Origin` and `Sec-Fetch-*` headers as a browser sends them | The circuit opens and an interactive click works (circuit test) |
| Step-up and profile code checks with no pending sign-in | The code is accepted; a replay of the same step is refused; a pending sign-in of the same admin in another client still completes |
| Keep-alive with `IdleTimeout = 5 min` and `SecurityStampValidationInterval = 30 min`: keep-alive every 100 s for 20 min, then a page load | Each keep-alive returns a new cookie; the page load is signed in; after `AbsoluteTimeout` the keep-alive gets 401 |
| Key persistence check with `WEBSITE_INSTANCE_ID` set (and with `WEBSITES_ENABLE_APP_SERVICE_STORAGE=false`) in Production | Start works with an information line / start fails |
| 401 without redirect: `/_blazor/negotiate`, the keep-alive and a POST without a cookie | 401, no `Location`; a GET page gives 302 to login |
| Open redirect: `ReturnUrl=//evil.example` and the unit table cases through the real login | 302 to the dashboard |
| Session fixation: a client sends an `AdminKit` cookie value from before sign-in, and a pending cookie of another admin | Sign-in issues a new value; the old values are refused; the pending cookie of admin A cannot complete for admin B |
| Session lifetime over HTTP: idle 31 min (fake time), absolute 8 h with activity | Redirect to login |
| Circuit idle: a circuit with no inbound activity for `IdleTimeout` | The circuit signs out and navigates to login (circuit test) |
| Circuit activity: inbound activity every 5 minutes for 40 minutes, no page load | Keep-alive calls renew the cookie; a full page load after 40 minutes is still signed in |
| Revocation: deactivate admin B, change B's password from another session, change B's roles (#5 seam), sign out everywhere | B's next request after the interval → login; B's open circuit ends (circuit test, spike A2) |
| `Mfa = Required` and a cookie with `amr=pwd` only | Rejected |
| Last SuperAdmin: deactivate or delete the only active SuperAdmin; two SuperAdmins deactivate each other in parallel | Refused; exactly one stays active |
| Self deactivate / delete | Refused |
| CLI: `create-superadmin --password x`, `reset-password --password x` | Exit 2, no change |
| CLI: password from env, from redirected stdin; existing email; policy failure | 0 / 0 / 1 / 1 |
| CLI: `setup-token` with an active SuperAdmin | Exit 1 |
| CLI: `reset-mfa`, `reset-password` | Stamp renewed, audit by `system:cli`; `reset-password` clears the lockout |
| Headers: CSP nonce equals the nonce on the import map script; HSTS on HTTPS and not on localhost; a host HSTS header is kept; `no-store`, `nosniff`, `no-referrer` | As section 9 |
| `RequireHost`, `AllowNetworks` (test sets `RemoteIpAddress`) | 404 |
| Allowlist with trust-all forwarded headers | Warning in the log at start |
| Key persistence: Production host without a key repository; with the opt-out; Development | Start fails; warning; warning |
| DP key store: two hosts on one database share a cookie; warning without encryptor | Cookie accepted by both; warning |
| Secrets in logs and audit: run the whole happy path and the failure cases with a capturing logger | No password, code, token, nonce or secret text in any log line or audit entry |
| CSP in a browser on `/login`, `/login/enroll`, `/invite`, `/admins` | No violation (the browser test of the security row) |

The #5 deny-matrix helper gets the `/admins*` pages and the profile.

## 13. Spike

Half a day before PR 2. Results go into this file.

| ID | Point to confirm on .NET 10 | Fallback |
|---|---|---|
| A1 | Static SSR form handler in the branch can call `SignInAsync("AdminKit")` and set the pending cookie before the response starts; a full POST and 302 work with `[ExcludeFromInteractiveRouting]` | Minimal-API POST endpoints in the branch for the form targets, pages render only |
| A2 | `OnValidatePrincipal` with `ShouldRenew` and a check time in the properties; a circuit timer that ends the session and a forced navigation from the layout; `CreateInboundActivityHandler` sees UI events and JS interop calls but not renders | Close the circuit with a JS interop `location.reload()`; the action-time check is the control either way |
| A3 | With the CSP of section 9, `blazor.web.js`, `<ImportMap>` with nonce, the two AdminKit scripts and MudBlazor load without a violation on SSR and interactive pages | Hash-based `script-src` for the import map |
| A4 | `PartitionedRateLimiter` in a branch middleware without `AddRateLimiter`, under `WebApplicationFactory` | `AddRateLimiter` with a prefixed policy name |
| A5 | `Net.Codecrete.QrCodeGenerator` 3.2.x on `net10.0`: no transitive package, SVG renders under the CSP, the package passes NuGetAudit | Own SVG renderer over its module matrix (`GetModule`) |
| A6 | The hosting "Request starting" log line contains the query string (confirms the fragment choice of Q4) | — |
| A7 | `Console.ReadKey(intercept: true)` with a terminal, and `Console.In.ReadLine()` with redirected input, in `RunAdminKitCommandsAsync` before the host starts | Only the environment variable and redirected input |
| A8 | `KeyManagementOptions.XmlRepository` is null for a host without `PersistKeysTo...`, and set after `PersistKeysToFileSystem` and after the admin schema option; the ephemeral provider can be detected from DI | Check only `XmlRepository`; document the ephemeral case |
| A9 | The hub `Origin` check in the branch sees the `Origin` header of the WebSocket upgrade and of negotiate under `TestServer` and Kestrel | Endpoint filter on the hub endpoints |
| A10 | The attempt reservation `UPDATE ... RETURNING` through EF Core (`FromSql` or `ExecuteSql`) in the unit of work, with `bytea` columns | Raw `NpgsqlCommand` on the unit's connection |

### Spike results (before PR 1: A5, A7, A8, A10)

PR 1 needs A5, A7, A8 and A10. They ran on .NET SDK 10.0.403 and PostgreSQL 17 on 2026-12-04. All
four pass; the design does not change. A1 to A4, A6 and A9 run before PR 2.

| ID | Result |
|---|---|
| A5 | Pass. `Net.Codecrete.QrCodeGenerator` 3.2.1 (2026-09-07, MIT): no package dependency for `net6.0` and `netstandard2.0`, no known vulnerability (NuGetAudit `all`, level `low`; `dotnet list package --vulnerable --include-transitive`). Namespace `Net.Codecrete.QrCodeGenerator`; `QrCode.EncodeText(text, QrCode.Ecc.Medium)`, `ToSvgString(border)`, `GetModule(x, y)`. The SVG has only `<svg>`, `<rect>` and `<path>` with `fill`: no script, style or event attribute. Detail for PR 2: the string starts with an XML declaration and a `DOCTYPE`; the renderer removes them before it writes the SVG inline into HTML |
| A7 | Pass. With a terminal (`script` pseudo-terminal), `Console.IsInputRedirected` is false and `Console.ReadKey(intercept: true)` reads a key without echo. With redirected input it is true and `Console.In.ReadLine()` reads the line. Both work in a host that is built but not started |
| A8 | Pass. Without `PersistKeysTo...`, `IOptions<KeyManagementOptions>.Value.XmlRepository` is null (the default repository is chosen later, at run time). It is set after `PersistKeysToFileSystem` and after an own `IConfigureOptions<KeyManagementOptions>`. An ephemeral provider is detected as `IDataProtectionProvider` of type `EphemeralDataProtectionProvider` |
| A10 | Pass. `Database.SqlQuery<T>($"UPDATE ... RETURNING ...")` with an unmapped result type runs the statement as written (no subquery, because nothing is composed on it), on the unit's connection and transaction, and maps a `bytea` column to `byte[]`. Attempts 1 to 5 return the row; attempt 6 returns no row (locked) |

### Details found in PR 1

- **SuperAdmin before #5.** `create-superadmin` and `setup-token` need the SuperAdmin role, and
  the roles tables come with #5. PR 1 adds an internal seam `IAdminSuperAdminRole`
  (`AssignAsync`, `AnyActiveAsync`, both in the caller's unit of work). Its default says "every
  active admin is a SuperAdmin" and assigns nothing: before #5 there are no roles and no
  permission checks. #5 replaces it with an implementation on `admin_roles` (with the row lock
  of section 6). **#5 must give the SuperAdmin role to the admins that exist when it lands**
  (admins created by `create-superadmin` before #5 have no `admin_roles` row): its migration or
  first sync inserts the row for every admin that has no role, else the only admin loses
  access. The last-SuperAdmin check stays #5's `EnsureNotLastSuperAdminAsync`; no PR 1
  command can remove a SuperAdmin, so PR 1 has no caller for it. The FK
  `admin_roles.admin_id → admins.id` is added by #5 if #4 PR 1 merges first (Q7).
- **Options that switch on hardening** (`Hsts`, `RequireHost`, `AllowNetworks`,
  `StoreDataProtectionKeysInAdminSchema`) come in PR 3 with their behavior, not in PR 1: an
  option that does nothing yet would let a host think it is protected.
- **The reservation `RETURNING`** also gives `mfa_enabled` (the next step) and
  `lockout_end IS NOT NULL` (this attempt started the lockout, for `auth.locked_out`).
- **TOTP HMAC-SHA1** uses `IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, ...)`, which
  CA5350 does not flag. RFC 6238 and authenticator apps need SHA-1; no rule is suppressed.
- **Parallel migrations.** With two pending migrations, eight parallel `admin-kit migrate` runs
  failed ("relation admins already exists"): EF Core locks the history table only per migration
  transaction. The migrator now holds a session-level advisory lock for the whole run, with no
  command timeout on the lock wait.
- **Credential checks outside a unit** (review round 1). The checks commit their own units
  (reservation, success write). Inside a caller's open unit they would join it, and a rollback
  would give the attempt back or keep a consumed recovery code. They throw
  `InvalidOperationException` when a unit is open. PR 2 calls them outside any unit.
- **App Service on Linux** (review round 1). An unset `WEBSITES_ENABLE_APP_SERVICE_STORAGE`
  counts as app storage only on Windows. On Linux only `true` does (a custom container has it off
  by default); else the start fails with the opt-out and the setting in the message.

### Spike results and details found in PR 2

A1, A2, A4 and A9 ran with PR 2 (.NET SDK 10.0.403). A3 (CSP) and A6 (log line) belong to PR 3
and PR 4.

| ID | Result |
|---|---|
| A1 | Pass. A static SSR form handler in the branch calls `SignInAsync("AdminKit")` and appends the pending cookie; `NavigationManager.NavigateTo` gives a 302 for a non-enhanced POST. In .NET 10 `NavigateTo` throws `NavigationException` unless the host sets the switch `...DisableThrowNavigationException`; the pages `return` after it in both cases |
| A2 | Changed. `OnValidatePrincipal` with `ShouldRenew` and a check time in the ticket properties works. **`CreateInboundActivityHandler` sees render acknowledgements too** (`CircuitHost.OnRenderCompletedAsync` goes through the inbound activity dispatcher in .NET 10), so a server push would count as activity. The activity source is user input that `adminkit-session.js` reports to the circuit (pointer, key, wheel, touch; at most once per minute). The circuit timer (30 s) and the layout keep-alive are as planned |
| A4 | Pass. A `PartitionedRateLimiter<HttpContext>` in a branch middleware works under `WebApplicationFactory` without `AddRateLimiter` |
| A9 | Pass. The branch middleware sees `Origin` on negotiate, on the long-polling requests and on the WebSocket upgrade under `TestServer` |

- **Validation before the branch.** In a host without a scheme of its own, `AdminKit` is the
  implicit default scheme, so the host's implicit `UseAuthentication` reads and validates the
  cookie before the branch (the branch reuses the result). There the path still has the prefix.
  The keep-alive path check and the cookie delete on reject use the admin-relative path and the
  admin cookie path in both cases; the reject deletes the cookie directly, not with
  `SignOutAsync` (which builds the path from the host's path base).
- **Pending cookie expiry** is a field in the protected payload, checked with `TimeProvider`,
  not `ITimeLimitedDataProtector` (it reads the system clock, so the 10-minute test needs no
  real wait).
- **Recovery code notice** is on the response of the recovery code POST (with a "Continue" link
  to the return URL), as the enrollment shows its codes; no query flag on the next page.
- **Enrollment confirm** reserves an attempt (the lockout applies to enrollment codes too).
- **Sign-out renews the security stamp** and so ends the admin's sessions on every device, not
  only the other tabs and circuits of this browser (review of PR 2). The plan had a cookie delete
  only, which left other open tabs usable until the idle limit.
- **The session keeper** is an internal C# component, rendered by type from `AdminLayout`, so it
  is not public API.
- **Not in PR 2, moved to a later PR:** `/setup`, `/step-up` and the own profile page (with
  re-enrollment). `/step-up` sends an admin without MFA to `/profile/mfa`, so they come together.
  The interactive long-polling test (a click in a circuit) needs a browser; PR 2 tests the
  long-polling transport over HTTP (negotiate, handshake POST with `Origin`, poll GET without it).

### Spike results and details found in PR 3

| ID | Result |
|---|---|
| A3 | Pass. With the CSP of section 9, `blazor.web.js`, MudBlazor and `adminkit-session.js` load, and the circuit connects over the WebSocket, without a violation on `/login`, `/login/mfa`, `/login/enroll` (inline SVG QR code), the interactive dashboard and the 404 page (Chromium, Playwright). The shell has no `<ImportMap>` (core PR 3), so the nonce is only on the two `<script>` tags |

- **`Sec-Fetch-Site` for every admin request** (the gap that the PR 2 review found). The hub had
  the rule, but the cookie handler slides the cookie for every request that carries it, before
  `OnValidatePrincipal`, and the `SameSite=Strict` cookie also goes with the requests of a
  same-site page on another origin. So such a page could keep an unused session alive with an
  image tag. Now: (1) a branch step refuses (403) a request whose `Sec-Fetch-Site` is present
  and not `same-origin`, except a top-level navigation (GET or HEAD, `navigate`, `document`);
  (2) the handler's `SlidingExpiration` is off, and `OnValidatePrincipal` renews (sliding rule,
  stamp check, keep-alive) only when `Sec-Fetch-Site` is absent, `same-origin` or `none`. Step 2
  is needed because in a host without its own scheme the cookie is validated before the branch.
  The keep-alive of another origin gets 403 now (was 400).
- **`X-Frame-Options` is always `DENY`.** Antiforgery sets `SAMEORIGIN` on every page with a form,
  so "keep a host value" would have kept it. The other general headers keep a host value.
- **Blazor's own CSP is off.** The interactive server endpoint of .NET 10 adds
  `frame-ancestors 'self'` as a second CSP header; `ContentSecurityFrameAncestorsPolicy = null`
  removes it, since the branch policy has `frame-ancestors 'none'` on every HTML response.
- **`object-src 'none'`** is added to the architecture policy (plugins are not used).
- **`'strict-dynamic'`** (review of PR 3): with `'self'` alone the nonce added no protection,
  because every script URL of the host origin was allowed. A browser test injects a same-origin
  `<script src>` without the nonce and checks that it is blocked.
- **Admin headers are locked** (review of PR 3). A host `OnStarting` callback registered before the
  branch runs after the admin one and could replace the CSP, `X-Frame-Options` and
  `Cache-Control`. The branch wraps `IHttpResponseFeature` so those three keep the admin value (a
  host CSP is added next to it).
- **Refused requests skip the session check** (review of PR 3). With AdminKit as the host's only
  scheme the cookie is validated before the branch; `OnValidatePrincipal` now rejects a request
  that the allowlist or the `Sec-Fetch-Site` check refuses before the stamp check and renewal.
- **The nonce is on the `HttpContext`**, not in a scoped `AdminCspNonce` service: the 404 page is
  rendered again in a new scope and must use the nonce of the header.
- **Key store and a host repository** together stop the start (`InvalidOperationException`)
  instead of one of them being used silently. The table came with the migration `Admins` in
  PR 1, so PR 3 has no migration.
- **`AllowNetworks`** refuses a network with bits set after the prefix (`10.0.0.1/8`): .NET 10
  `IPNetwork.TryParse` accepts it.
- **Browser test dependency.** The CSP browser test uses `Microsoft.Playwright` in the
  integration tests only (not packed; ADR-0008 is about package dependencies). The test installs
  Chromium on the first run.
- **Not in PR 3, moved to PR 4:** `/setup`, `/step-up` and the own profile page (with
  re-enrollment). Section 15 does not list them for PR 3; they stay together (section 13, PR 2).
  The browser test covers `/invite` and `/admins` when PR 4 adds them.

### Details found in PR 4

- **Pages and services.** Interactive pages `/admins`, `/admins/invite` and `/admins/{id}`
  (`[AdminPermission("admins.manage")]`) call `IAdminManagementService`; the menu entry is in the
  built-in `admins` module (#7). Static SSR pages: `/invite`, `/reset-password` and `/setup`
  (anonymous, `AdminLinkService`), `/step-up`, `/profile` and `/profile/mfa` (`[AdminAnyAdmin]`,
  `AdminProfileService`). They use the plain sign-in layout; the user name in the app bar links
  to `/profile`.
- **Lock order** (A1): an action on another admin checks the caller (E1) and A3 (E7, the target's
  set is a subset of the caller's), then calls `EnsureNotLastSuperAdminAsync` (the SuperAdmin role
  row lock), then writes the admin row with `WHERE version = @version` (A6), the stamp and the audit
  entry. Two SuperAdmins that deactivate each other in parallel leave exactly one active.
- **Step-up redirect.** A page that is denied only for MFA goes to `/step-up?ReturnUrl=...`: the
  cookie handler (first request), the route view (interactive navigation) and the layout's error
  boundary (a denied action) all send the browser there with a full load. This replaces the hint
  and the sign-out link of #5. The access-denied page with `reason=mfa` shows a link to it.
- **Re-enrollment ticket.** `/profile/mfa` step 1 (password, and a current code when MFA is on)
  makes a new pending secret and a Data Protection ticket (purpose `AdminKit.Reenroll.v1`, admin
  ID, stamp, 10 minutes) in a hidden field. The confirm needs the ticket with the current stamp
  and writes without the pending sign-in nonce (`ConfirmAsync(..., null)`), so a pending sign-in
  elsewhere is not touched. The stamp renewal of the confirm ends the ticket.
- **Own changes keep this session.** Password change, re-enrollment, new recovery codes and "sign
  out other sessions" renew the stamp and sign the current session in again with the same
  `auth_time` (the absolute limit does not restart). "Sign out everywhere" on the profile ends the
  other sessions only; `/logout` already ends all of them.
- **A revoked session gets no new cookie** (review of PR 4). The refresh after a profile change or
  a step-up reads the admin row once and issues the cookie only when the stored stamp is the one
  the session may continue with and the admin is active; a profile change also locks the row and
  compares the session's stamp claim inside its unit, and the re-enrollment confirm writes only
  with the session's stamp. Else the session is signed out and `auth.session.revoked` is audited.
  So a stolen cookie that was revoked (sign out everywhere, reset link, MFA reset, deactivate)
  cannot renew itself inside the stamp validation interval.
- **Token form.** The token script fills the token field of the form with `data-adminkit-token`,
  removes the fragment with `history.replaceState` and sends the form once. The shell loads it on
  every page (with the CSP nonce, as the other shell scripts); it does nothing without such a form.
- **`/setup` POST with an active SuperAdmin.** Blazor answers 400 when a POST names a form that the
  page does not render. So the page always renders the form, and the handler answers 404.
- **After `/setup` or `/invite`** with `Mfa = SensitivePermissionsOnly` the browser goes to
  `/login?signin=created`; with `Required` to the enrollment, as planned.
- **Password rules** have codes (`AdminPasswordProblem`), so the pages show the localized text; the
  command line keeps the English text.
- **Display name** has at most 100 characters (the column has no limit).
- **Audit.** Management and profile actions write through `IAdminAuditLog.WriteAsync` (actor from
  the context) in the unit of the change. Anonymous link flows use the auth hook with an explicit
  actor (the new admin, `system:setup`, or anonymous for a failed accept with the reason
  `accepted`, `revoked`, `expired`, `inviter`, `email_taken` or `conflict`). New action:
  `admins.display_name.change`.
- **Not in PR 4:** the events `AdminCreated`, `AdminDeactivated`, `AdminDeleted` and
  `AdminLockedOut` (section 10). There is no event publisher yet; the module API PR that adds
  events publishes them. The FK `admin_roles.admin_id → admins.id` already came with #5.

## 14. Risks

- **R1: lockout as denial of service.** Anybody who knows an admin email can keep it locked
  (5 tries per 15 minutes). Mitigations: per-IP rate limit, `RequireHost` and IP allowlist,
  `unlock`. Accepted for 0.1 (decision Q6). A later option: lockout per (account, IP) in addition.
- **R2: links shown to the SuperAdmin.** No email in 0.x, so the invite and reset links pass
  through the SuperAdmin's hands and a chat or mail of the team's choice. Single-use, hashed,
  short-lived, revocable. Documented.
- **R3: a stolen full cookie stays valid until the idle limit, the absolute limit or a stamp
  change.** Cookie flags, HSTS, `__Secure-`, short limits. "Sign out everywhere" is the user
  control.
- **R4: Data Protection key loss** makes TOTP secrets unreadable (section 8). The start check
  makes it rare; recovery codes and `reset-mfa` are the way back.
- **R5: TOTP at the step boundary.** Two codes in the same 30 s window: the second is refused.
  A user who signs in twice within 30 s waits for the next code. The message says "Wait for a new
  code" when the reason is a replay of the current step (it does not tell more to an attacker
  who already has the code).
- **R6: order with #3 and #5.** PR 2 needs core PR 2; PR 4 needs #5 PR 3. Seams with no-op
  defaults (`IAdminSecurityStamp` is defined by whoever merges first; the FK by the PR that
  merges second, permissions Q7).
- **R7: rate limit per IP behind a proxy without forwarded headers.** All clients share the
  proxy IP and the limit hits everyone. The guide says to configure forwarded headers.
- **R8: per-request stamp query.** At most one indexed query per cookie per minute per instance,
  plus one keep-alive per active tab per `IdleTimeout / 3`. Fine for admin traffic.
- **R9: core PR 2 behavior.** At 9dfb875 core PR 2 has no hub `Origin` check, always redirects to
  login, and hard-codes `IsMfaSession => false`. #4 PR 2 owns all three (sections 7 and 9). If
  the #24 fix round adds one of them, #4 PR 2 keeps the core version and only adds the tests.
- **R10: host middleware that reads the form or logs bodies** before `MapAdminKit` could log
  passwords. AdminKit cannot stop it; the guide says to keep body logging off for the admin
  prefix.
- **R11: timing differences that remain.** Every failure runs one hash, but a known account also
  runs the reservation `UPDATE` and, for an active admin, the audit insert; an unknown email does
  not. The difference is a few milliseconds against about 100 ms of hashing, and network jitter
  hides most of it. Not removed in 0.1: an equal database write for unknown emails would cost a
  write per attack request. The per-IP limit bounds the number of samples.
- **R12: log and audit flood.** An attacker controls the number of failed sign-ins. Audit rows
  are bounded by the per-account lockout (5 per 15 minutes per admin). Log warnings for unknown
  emails and 429s are rate limited per IP (section 10). Many IPs can still grow the log; the host
  log pipeline limits apply. Documented.

## 15. PR split

1. **Spike** A1 to A10 (no PR to `main`); results in this file.
2. **PR 1: accounts core and CLI.** Migration `Admins` (all tables and columns of section 3),
   entities, password hasher instance and policy, TOTP and Base32, token, nonce and recovery code
   helpers, the attempt reservation, `IAdminSecurityStamp`, options of section 11 with
   validation, the key persistence start check, CLI `create-superadmin`, `setup-token`, `unlock`,
   `reset-mfa`, `reset-password`, audit hook (no-op), ADR-0008 update with the pinned QR package
   version, ADR-0004 wording (decision Q1), unit tests and CLI integration tests.
3. **PR 2: sign-in and session.** The pages of section 4 except invite and reset, pending cookie
   with the server-side nonce, enrollment with the pending secret and QR, claims and `amr`, the
   real `IsMfaSession`, cookie options with the 401 rules, `OnValidatePrincipal`, circuit
   revalidation, idle end and keep-alive, the hub `Origin` check, decrypt failure paths, return
   URL, rate limiter, own profile page. Integration tests of section 12 for these.
4. **PR 3: hardening.** Headers and CSP nonce, HSTS, `RequireHost`, `AllowNetworks` and the
   forwarded headers warning, Data Protection key store and its warning, browser CSP test.
5. **PR 4: admin management and invitations.** `/setup`, `/step-up` and the own profile page
   (moved from PR 2, section 13), `/admins` pages, invitations and reset links with
   the two-step form, the token script, deactivate/reactivate/delete with the #5 last-SuperAdmin
   check, role picker, FK to `admin_roles` if #5 merged first, events. Closes #4.

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry, `PublicAPI.Unshipped.txt`
lines, `docs/architecture.md` updated where this plan adds a detail (the pending cookie and its
nonce, `admin_tokens`, the new columns, the hash formats, the attempt reservation,
`adminkit:auth_time`, the keep-alive, the key persistence check, the header list, the hub `Origin`
check, the return URL rule, the token-in-fragment rule, the CLI commands, the audit action names).

## 16. Decisions (maintainer answers in the plan review)

| # | Question | Decision |
|---|---|---|
| Q1 | Identity core: `UserManager` with own stores, or `PasswordHasher` plus own lockout and TOTP | Own services with `PasswordHasher<AdminAccount>` (section 2). PR 1 changes the ADR-0004 wording to "uses the Identity password hasher; lockout and TOTP follow the Identity semantics with an own replay-safe implementation" |
| Q2 | QR package | `Net.Codecrete.QrCodeGenerator` 3.2.x (MIT, no package dependencies, SVG output, release 2026-09), if spike A5 passes. The exact version is pinned and recorded in ADR-0008. Fallback: own SVG renderer over its module matrix. `QRCoder` fails ADR-0008 (`System.Drawing.Common` on net6.0) |
| Q3 | Recovery for the only SuperAdmin without an authenticator, or with a lost password | CLI `reset-mfa` and `reset-password`. Both renew the stamp and are audited as `system:cli`; `reset-password` also clears the lockout |
| Q4 | Invite and reset token in the URL | URL fragment plus a small static script, paste field without JavaScript, and a two-step form: POST the token, then the form shows the email and carries the token in a hidden field (section 5) |
| Q5 | Session defaults | Idle 30 min sliding, absolute 8 h, stamp check every 1 min; idle limit and renewal in circuits (section 7) |
| Q6 | Lockout defaults and the SuperAdmin | 5 attempts, 15 min, every admin also the SuperAdmin, with the atomic reservation (section 4). Limits per account and per IP only; no global limit, so a flood from many addresses cannot block every sign-in |
| Q7 | `create-superadmin` when a SuperAdmin exists | Allowed, audited (`admins.create`, source `cli`). The setup token stays blocked |
| Q8 | HSTS from the admin branch | On by default, HTTPS only, no `includeSubDomains`, never replaces a `Strict-Transport-Security` header that the host set; `o.Hsts = false` turns it off |
| Q9 | Data Protection key store scope | The application key ring. The guide says that host cookies and antiforgery use it too |
| Q10 | Email for invitations and resets | None in 0.x; the link is shown once. A host hook can come later |
| Q11 | Breached-password check | Not in 0.1. A host hook later |
| Q12 | Anonymous sign-in pages and the #5 page scanner | The scanner accepts `[AllowAnonymous]` only on `AdminKit` assembly pages. The PR (#4 PR 2 or #5 PR 1) that merges second adds the rule |

No open questions at the moment.

## Revision log

- Round 2 (plan review CHANGES, 1 🔴 and 5 🟠): atomic attempt reservation before every
  password, TOTP and recovery code verify, hasher for every failure, recovery code consumed with
  `used_at IS NULL`, a correct password does not reset the counter before MFA, parallel-burst
  tests (section 4); server-side single-use nonce and a per-page step check for the pending cookie
  (sections 3, 4); idle limit in circuits from inbound activity and a keep-alive for cookie
  renewal (section 7); `totp_pending_secret`, moved to `totp_secret` only on confirm (sections 3,
  4); key persistence start check and decrypt failure paths without a 500 (section 8); #4 PR 2
  owns the hub `Origin` check, the 401 for the hub and non-GET requests and the real
  `IsMfaSession` (sections 1, 7, 9, 15; #24 at 9dfb875 has none of them, and its fix round has no
  open thread on them); no global rate limit; HSTS never replaces a host header; Q1–Q12 recorded
  as decisions; risks R11 (timing) and R12 (log flood); spike A8–A10.
- Round 3 (plan review round 2: 1 🟠, 3 🟡; no further review round): hub `Origin` check
  requires an exact `Origin` only on WebSocket upgrades and non-GET requests, a GET without
  `Origin` is refused only on a cross-origin `Sec-Fetch-Site`, long-polling test (section 9);
  a separate TOTP update without the nonce condition for step-up and profile checks (section 4);
  the keep-alive always renews the cookie within the absolute limit (section 7); the key
  persistence check detects Azure App Service, and the guide names IIS and mounted key
  directories with the opt-out (section 8).
