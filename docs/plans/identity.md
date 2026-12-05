# Implementation plan: ASP.NET Core Identity adapter (#9)

- Issue: #9 (ASP.NET Core Identity adapter, package `AdminKit.Identity`)
- Status: round 4, after plan review round 3 (CHANGES: 1 🟠, fixed with option (b)). All findings
  of rounds 1 to 3 are fixed in this text; no further review round. Q1 to Q11 (section 15) are decisions. No code yet.
- Fixed decisions: ADR-0007 (one `IAdminUserStore` per user type; `AdminKit.Identity` implements
  it over `UserManager<TUser>`), ADR-0008 (dependency policy), ADR-0009 (public API tracking) and
  the users plan ([users.md](users.md)): the store contract (section 3), `AddUserStore<TStore>`
  (section 4), the child scope and timeout per store call (section 9), PII rules (section 10). The
  users plan gives #9 an acceptance criterion: **a required per-type filter, applied in every
  method** (users plan section 3, risk R9).
- Builds on: the #8 contract (#8 PR 1, branch `feat/users-core`, not pushed when this plan was
  written). This plan uses the contract as `users.md` section 3 gives it. If PR 1 changes a type
  name or a signature, this plan follows PR 1, and the revision log records the change.

## 1. Scope

| In #9 (0.1) | Not in #9 |
|---|---|
| New package `AdminKit.Identity` | Admin accounts (they use AdminKit's own Identity core, ADR-0004) |
| `AdminIdentityUserStore<TUser, TKey>`: the read interface and the four capability interfaces of #8 over `UserManager<TUser>` | User models that do not derive from `IdentityUser<TKey>` (Q3); host user stores without `IQueryableUserStore` (Q5: the start fails) |
| A required per-type filter on every query, every lookup by ID and on custom search results; a start check that no write can move a user out of its type | A role or claim filter option (Q4: a navigation in the expression does it) |
| `AdminKitBuilder.AddIdentityUsers<TUser>(key, filter, configure)` and the `TKey` overload | The confirmation endpoints of the host (the link in the email calls `ChangeEmailAsync` and `ResetPasswordAsync` in the host's own app) |
| Built-in profile fields from `IdentityUser<TKey>` and custom properties through field mappings | Edit of `EmailConfirmed`, `PhoneNumber`, `TwoFactorEnabled`, roles or claims (Q7) |
| Change email and password reset through Identity tokens and host sender callbacks | Sending email. The host sends every message |
| Block and unblock through lockout and the security stamp | Revocation of host refresh or bearer tokens (host callback `OnBlockChanged`, section 7) |
| The session check interval in the guide (Q11) | Changes to host Identity options (AdminKit only reads them) |
| Tests against a real Identity store (EF Core + PostgreSQL, Testcontainers) | Pages, permissions, audit (all in #8) |
| Sample host: one Identity user type | The `release.yml` package-count fix (own PR, before #9) |

## 2. Package and dependencies

```text
src/AdminKit.Identity/
  AdminKit.Identity.csproj         FrameworkReference Microsoft.AspNetCore.App; ProjectReference AdminKit (Q1)
  AdminIdentityUserStore.cs        internal sealed store (Q2)
  AdminIdentityUserOptions.cs      public options for one user type
  AdminIdentityFieldMap.cs         internal: compiled field mappings
  AdminIdentityCallbacks.cs        public callback context types
  AdminIdentityCallbackException.cs
  AdminKitBuilderIdentityExtensions.cs
  PublicAPI.Shipped.txt / PublicAPI.Unshipped.txt
tests/AdminKit.Identity.Tests/     store tests on PostgreSQL (section 11)
```

- `UserManager<TUser>`, `IdentityUser<TKey>`, `IdentityOptions`, `SecurityStampValidatorOptions`
  and the token providers are in the shared framework (`Microsoft.AspNetCore.Identity`,
  `Microsoft.Extensions.Identity.Core`, `Microsoft.Extensions.Identity.Stores`, checked in
  `Microsoft.AspNetCore.App` 10.0). The package adds **no NuGet package**.
- **Reference to `AdminKit` (Q1).** `AdminKitBuilder` and `AddUserStore<TStore>` are in `AdminKit`
  (users plan section 4), and the registration in issue #9 is an extension method on
  `AdminKitBuilder`. Async `Count` and `ToList` on `UserManager.Users` need EF Core
  (`EntityFrameworkQueryableExtensions`), which comes with `AdminKit` (ADR-0003). A host that uses
  this package always references `AdminKit`, so the reference adds no package to the host. PR 1
  amends ADR-0008 ("`AdminKit.Identity`: `AdminKit`, and through it `AdminKit.Abstractions` and EF
  Core") and ADR-0007 ("for any `TUser`" becomes "for any `TUser` that derives from
  `IdentityUser<TKey>`").
- Test-only packages (not shipped): `Microsoft.AspNetCore.Identity.EntityFrameworkCore` (the EF
  Core Identity store), and the existing `Testcontainers.PostgreSql` and
  `Npgsql.EntityFrameworkCore.PostgreSQL`.
- Packing: the project is under `src/`, so `Directory.Build.props` packs it with XML docs, the
  public API analyzers and package validation. The `release.yml` package-count step is fixed in
  its own PR, not in this plan.

## 3. Concepts

```text
builder.AddIdentityUsers<AppUser>("customer", filter: u => u.Kind == "customer", configure: o => ...)
   │ adds the Identity fields, runs configure(o), checks the options (I1 to I7, I10, I12)
   │ masks the capabilities (section 10)
   │ AddKeyedSingleton<AdminIdentityTypeSettings<AppUser>>("customer", compiled settings)
   ▼
builder.AddUserStore<AdminIdentityUserStore<AppUser, string>>("customer", t => ...)     (#8)
   ▼  on start: I8, I9, I11 (need the container)
   ▼  per store call, in the #8 child scope:
AdminIdentityUserStore<AppUser, string>([ServiceKey] key, UserManager<AppUser>, settings[key], options)
   │ base query = userManager.Users.Where(filter)          (every read and every write starts here)
   ▼
UserManager<AppUser>  →  host IUserStore (EF Core, or other queryable store)
```

- One `UserManager<TUser>` can serve several user types (for example a `Kind` column). Each key has
  its own filter and its own settings. The store reads its key with `[ServiceKey]` and resolves the
  settings of that key.
- The store holds no state. The #8 child scope gives it a fresh `UserManager<TUser>` and a fresh
  host `DbContext` per call (users plan section 9).

## 4. Public API

All types are in namespace `AdminKit`. Every public member gets XML docs and a
`PublicAPI.Unshipped.txt` line.

```csharp
public static class AdminKitBuilderIdentityExtensions
{
    /// Registers an app user type over ASP.NET Core Identity. The filter is required: it selects
    /// the users of this type, and the store applies it to every query and every lookup by ID.
    /// It must not read a member that the store writes (start check I12). Pass u => true only
    /// when all users of TUser are of this one type.
    public static AdminKitBuilder AddIdentityUsers<TUser>(this AdminKitBuilder builder, string key,
        Expression<Func<TUser, bool>> filter, Action<AdminIdentityUserOptions<TUser>> configure)
        where TUser : IdentityUser;

    public static AdminKitBuilder AddIdentityUsers<TUser, TKey>(this AdminKitBuilder builder,
        string key, Expression<Func<TUser, bool>> filter,
        Action<AdminIdentityUserOptions<TUser>> configure)
        where TUser : IdentityUser<TKey>
        where TKey : IEquatable<TKey>;
}

public sealed class AdminIdentityUserOptions<TUser> where TUser : class
{
    /// The #8 options of this user type (DisplayName, Fields, Capabilities, Icon, Order,
    /// StoreTimeout, UseStrings). The Identity fields are already in Fields (section 6); configure
    /// can remove or change them. NotifiesOldEmail is set from NotifyOldEmail, not by hand (I7).
    public AdminUserTypeOptions Type { get; }

    /// The display name of a user. Default: UserName, else Email, else the ID.
    public Expression<Func<TUser, string?>>? DisplayName { get; set; }

    /// Optional host properties for the built-in CreatedAt and LastSignInAt (Identity has none).
    public Expression<Func<TUser, DateTimeOffset?>>? CreatedAt { get; set; }
    public Expression<Func<TUser, DateTimeOffset?>>? LastSignInAt { get; set; }

    /// Maps a field of Type.Fields to a property of TUser (section 6).
    public AdminIdentityUserOptions<TUser> MapField<TValue>(string fieldKey,
        Expression<Func<TUser, TValue>> property);

    /// Replaces the default search (section 5). Gets the filtered query and the trimmed text. The
    /// store applies the filter again to the result.
    public Func<IQueryable<TUser>, string, IQueryable<TUser>>? Search { get; set; }

    /// True (default): the list shows the total count. False: no count query; HasMore comes from
    /// one extra row (for a large table).
    public bool CountTotal { get; set; } = true;

    /// Required for the ChangeEmail capability: sends the confirmation to the new address.
    public Func<AdminIdentityEmailChangeContext<TUser>, CancellationToken, Task>?
        SendEmailChangeConfirmation { get; set; }

    /// Required for the ChangeEmail capability, unless SkipOldEmailNotice is true: tells the old
    /// address that a change was requested. Sets Type.NotifiesOldEmail.
    public Func<AdminIdentityEmailChangeNoticeContext<TUser>, CancellationToken, Task>?
        NotifyOldEmail { get; set; }

    /// True: ChangeEmail is offered without NotifyOldEmail. An explicit opt-out (I10).
    public bool SkipOldEmailNotice { get; set; }

    /// Required for the ResetPassword capability: sends the reset message to a confirmed address.
    public Func<AdminIdentityPasswordResetContext<TUser>, CancellationToken, Task>?
        SendPasswordReset { get; set; }

    /// Optional: runs after a block or unblock was saved (for example to revoke refresh tokens).
    public Func<AdminIdentityBlockContext<TUser>, CancellationToken, Task>? OnBlockChanged { get; set; }
}

public sealed class AdminIdentityEmailChangeContext<TUser> where TUser : class
{
    public required IServiceProvider Services { get; init; }  // the #8 child scope
    public required TUser User { get; init; }
    public required string NewEmail { get; init; }
    /// The change email token. Use it only in the confirmation link. Never log or store it.
    public required string Token { get; init; }
}
// AdminIdentityEmailChangeNoticeContext<TUser>: Services, User, OldEmail, NewEmail (no token).
// AdminIdentityPasswordResetContext<TUser>:   Services, User, Token, ConfirmedEmail,
//                                             ConfirmedPhoneNumber (each null when not confirmed).
// AdminIdentityBlockContext<TUser>:           Services, User, Blocked.

/// Thrown by the store when a host callback throws. It has no inner exception and no text of
/// the host exception, because that text can hold a token or a link (section 8).
public sealed class AdminIdentityCallbackException : Exception
{
    /// SendEmailChangeConfirmation, NotifyOldEmail, SendPasswordReset or OnBlockChanged.
    public string CallbackName { get; }

    /// The full type name of the exception that the callback threw.
    public string InnerExceptionType { get; }
}
```

- The contexts are `sealed class` with `init` properties (the #8 rule), so a later property is not
  a break. The admin's reason is not in a context: it is for the audit, not for the user.
- `AdminIdentityCallbackException.Message` is a fixed text: "The host callback
  `<CallbackName>` threw `<InnerExceptionType>`."
- `AdminIdentityUserStore<TUser, TKey>` is `internal sealed` (Q2). `AddUserStore<TStore>` reads the
  capability interfaces from `typeof(TStore)`; an internal type argument from another assembly is
  allowed. A host cannot call `AddUserStore<...>` with it, so no host can register the store
  without a filter.
- The store implements `IAdminUserStore`, `IAdminUserProfileStore`, `IAdminUserEmailStore`,
  `IAdminUserPasswordStore` and `IAdminUserBlockStore`. The registration masks the capabilities
  (section 10). No change to the #8 public types.

## 5. Reads: filter, lookup by ID, search, paging

**Base query.** Every member starts from `userManager.Users.Where(filter)`. There is no other path
to a user: no member calls `FindByIdAsync` or `FindByNameAsync`. (`FindByEmailAsync` is used only
for the uniqueness check of a new email, section 7; it returns no user to the admin.)

**Lookup by ID** (`FindAsync` and the first step of every write):

1. Convert the string ID to `TKey` with the invariant `TypeConverter` of `TKey` (the conversion
   that Identity's `UserStoreBase.ConvertIdFromString` uses). The ID is accepted only when
   `ConvertToInvariantString(key)` gives back the same string (ordinal comparison). So `0x1A`,
   `#1A`, `+26` or `026` for an `int` key, and a `Guid` in braces or in upper case, are "not
   found", and the audit always has the canonical ID. A value that does not convert, or that is
   longer than 200 characters, is also "not found". No exception goes out.
2. `baseQuery.Where(u => u.Id == key)` built as an `Expression.Equal` on the `Id` member (EF
   translates it for `string`, `Guid`, `int`, `long`), then `SingleOrDefaultAsync`.
3. No row → `null` for `FindAsync`, `AdminUserResult.NotFound()` for a write. An ID of a user of
   another type is in the table but not in the filter, so it is not found, with the same result
   as an ID that does not exist (no type oracle).

**Search** (`AdminUserQuery.Search`, trimmed, 1 to 200 characters):

- Default: `NormalizedUserName.StartsWith(n)`, `NormalizedEmail.StartsWith(n)` (with `n` from
  `userManager.NormalizeName` and `NormalizeEmail`), or `Id == key` when the text is a canonical
  `TKey`. Prefix match, so an index on the normalized columns (Identity creates them) can serve
  it. The value is a parameter; EF escapes `%` and `_` in `StartsWith` (test with both).
- `Search` replaces the default for a host that needs `Contains`, a phone number or a full-text
  index. It gets the filtered query, and the store applies `.Where(filter)` again to the query
  that `Search` returns. So a `Search` that builds a new query from another source (for example
  `userManager.Users`) cannot widen the type.

**Filters and sort.**

- `Blocked` → the blocked predicate (section 9).
- A field filter (Text, Boolean, Choice, `Filterable = true`) → `Expression.Equal` on the mapped
  member. A Text filter is an exact match.
- Sort: `display_name` → the `DisplayName` member when it is a plain member, else
  `NormalizedUserName`; `email` → `NormalizedEmail`; `created_at` → `CreatedAt` when mapped, else
  the default; a `Sortable` field → its member. Every sort adds `ThenBy(u => u.Id)`, so offset
  pages are stable. Default order: `NormalizedUserName`, then `Id`.

**Paging.** `Skip(PageIndex * PageSize).Take(PageSize)`, then `TotalCount` with `CountAsync` on the
same filtered query (before skip and take). `HasMore = (PageIndex + 1) * PageSize < TotalCount`.
With `CountTotal = false`, the store takes `PageSize + 1` rows, sets `HasMore` from the extra row
and leaves `TotalCount` null.

**Async.** When `query.Provider is IAsyncQueryProvider` (EF Core), the store uses `ToListAsync`
and `CountAsync` with the call's token. Otherwise (an in-memory queryable store) it uses the sync
LINQ methods; such a store has its data in memory.

**`SupportsQueryableUsers = false`** (a host `IUserStore` without `IQueryableUserStore`): the
start fails (I8, Q5). There is no second path with a compiled filter.

## 6. Profile fields

Built-in Identity fields that the registration adds to `Type.Fields` before `configure` runs:

| Key | From | Kind | Editable | In list | Filterable | Audit values |
|---|---|---|---|---|---|---|
| `user_name` | `UserName` | Text, max 256, required | yes (Q6) | yes | no | no |
| `phone_number` | `PhoneNumber` | Phone, max 256 | no (Q7) | no | no | no |
| `phone_number_confirmed` | `PhoneNumberConfirmed` | Boolean | no | no | yes | yes |
| `two_factor_enabled` | `TwoFactorEnabled` | Boolean | no (Q7) | no | yes | yes |
| `lockout_end` | `LockoutEnd` | DateTime | no | no | no | yes |
| `access_failed_count` | `AccessFailedCount` | Integer | no | no | no | yes |

- The #8 built-in values come from Identity: `Id` (canonical string form of `TKey`),
  `DisplayName`, `Email`, `EmailConfirmed`, `IsBlocked` (section 9), `CreatedAt` and
  `LastSignInAt` (mapped or null). `PendingEmail` is always null: Identity keeps a pending change
  only in the token (Q8). `Version` is `ConcurrencyStamp`.
- `email` is reserved in #8. The email changes only through the change email flow (section 7).
- A host can make `phone_number` editable in `configure` (`Editable = true`). The guide says what
  this opens: an admin who sets a number can receive a reset there once it is confirmed, so the
  host must confirm a new number with the user (Identity's `ChangePhoneNumberAsync` flow), and
  the store sets `PhoneNumberConfirmed = false` and updates the stamp on a phone change.
- **Custom properties.** The host adds an `AdminUserField` to `Type.Fields` and maps it:

  ```csharp
  o.Type.Fields.Add(new AdminUserField { Key = "country", Label = "Country",
      Kind = AdminUserFieldKind.Choice, Editable = true, ShowInList = true, Filterable = true,
      AuditValues = true, Choices = [...] });
  o.MapField("country", u => u.Country);
  ```

  The mapping must be a plain member access on `TUser` (property or field, one level). For an
  editable field the member must have a public setter, and the filter must not read it (I12): an
  editable `Kind` would let an admin move a user into another type. The value type must match the
  kind (`users.md` section 3, "Value types by kind"); `int` and `short` widen to `long`,
  `DateTime` (UTC) to `DateTimeOffset`. Checks I3 to I5 (section 10).
- Values: one compiled getter per field, run on the loaded entity. The list loads the entity
  rows (no projection): the Identity user row is small, and a projection per field set is extra
  code.

## 7. Writes

Every write runs in this order: lookup by ID through the filter (section 5) → checks → change →
one save → callbacks. There is no filter check before the save: a write cannot move a user out
of its type, because I12 fails the start when the filter reads any member that the store writes
(section 10). A check on the entity before the save would also be wrong for a filter over a
navigation (for example roles, Q4): the navigation is not loaded on the tracked entity, so the
compiled filter would refuse every write.

`UserManager` methods take no `CancellationToken` (they use `UserManager.CancellationToken`), so
the store calls `ThrowIfCancellationRequested` before each step and before the save, never after
the save. The #8 `WaitAsync` covers the rest (users plan section 9).

**Profile edit** (`UpdateProfileAsync`):

1. `Version` set and not equal to `ConcurrencyStamp` → `Conflict`.
2. Set each changed mapped member on the tracked entity. `user_name` changed (or `phone_number`
   changed, when the host made it editable; then also `PhoneNumberConfirmed = false`) →
   `UpdateSecurityStampAsync(user)` when `SupportsUserSecurityStamp`, else `UpdateAsync(user)`.
   No such change → `UpdateAsync(user)`. Both run `UpdateUserAsync`: user validators (unique
   name and email), normalized names, one `IUserStore.UpdateAsync`, one save with the
   `ConcurrencyStamp` check.
3. Map the `IdentityResult` (section 8).

The setters `SetUserNameAsync` and `SetPhoneNumberAsync` are not used: each one saves, so a form
with two changes would save twice and could stop between the saves.

**Change email** (`RequestEmailChangeAsync`, capability only with `SendEmailChangeConfirmation`
and the old-address notice, section 10):

1. `NewEmail` equal (normalized) to the current email → `Conflict`.
2. `IdentityOptions.User.RequireUniqueEmail` and `FindByEmailAsync(NewEmail)` returns a user →
   `Conflict` ("email in use"). This lookup is on all users of `TUser`, not only this type: an
   email is unique in the Identity table. The result does not say which user or type has it.
3. `token = GenerateChangeEmailTokenAsync(user, NewEmail)`. Nothing is saved; the email changes
   only when the user opens the link and the host calls `ChangeEmailAsync(user, newEmail, token)`.
4. `SendEmailChangeConfirmation(context)`, then `NotifyOldEmail(context)` when the user has an
   email and `SkipOldEmailNotice` is false. A throw is wrapped (section 8).
5. `Success()`. The token stays in the store method and in the callback; it is not in a log, a
   result, an exception or a field.

**Password reset** (`SendPasswordResetAsync`, capability only with `SendPasswordReset`):

1. The user has no confirmed address (an email with `EmailConfirmed`, or a phone number with
   `PhoneNumberConfirmed`) → `Rejected` with the message key `identity.reset.no_address`.
2. `token = GeneratePasswordResetTokenAsync(user)`, then `SendPasswordReset(context)` with
   `ConfirmedEmail` and `ConfirmedPhoneNumber` (null when not confirmed). The context docs and the
   guide say: send only to these. Then `Success()`. No password change and no session change: the
   user changes the password through the host's reset page (`ResetPasswordAsync`, which updates
   the security stamp).
3. Why: with Q7 an admin cannot set an email, a phone number or a confirmation flag, so an admin
   cannot point a reset to an address of their own.

**Block and unblock** (`SetBlockedAsync`, capability only when the host store supports lockout
and security stamps, I11):

1. Block: already blocked → `Conflict` (the #8 rule for a repeated block). Else set
   `LockoutEnabled = true` (without it, `SignInManager` ignores `LockoutEnd`) and
   `LockoutEnd = DateTimeOffset.MaxValue`, then `UpdateSecurityStampAsync(user)`: one save, and
   the new stamp makes the host's security stamp validation refuse the old cookies.
2. Unblock: not blocked → `Conflict`. Else `LockoutEnd = null`, `AccessFailedCount = 0`,
   `UpdateSecurityStampAsync(user)`. `LockoutEnabled` stays `true` (Q9).
3. After the save: `OnBlockChanged(context)` when set (for example the host revokes refresh
   tokens). A throw there is wrapped (section 8) and #8 audits `failed`, but the block is saved:
   the guide says the callback must be idempotent, and the admin can block again (`Conflict`
   tells "already blocked").

Without `SupportsUserLockout`, `SignInManager` does not check lockout, so a block would do
nothing. Without `SupportsUserSecurityStamp`, `UpdateSecurityStampAsync` throws
`NotSupportedException`. I11 makes both a start failure while `Block` is on.

**How sessions end.** The stamp change ends a cookie session at the next stamp check of the host:
`SecurityStampValidatorOptions.ValidationInterval` (Identity default 30 minutes). AdminKit does
not change host options. The block result has no message (Q11): `AdminUserResult.Success()` and
`AdminActionResult.Success` carry no text in 0.1, and #8 shows its general block text. The
guide states that open sessions end within the host's interval, recommends an interval of 5 minutes or less. It also says that Identity bearer tokens
(`AddIdentityApiEndpoints`, `BearerTokenOptions.BearerTokenExpiration`) live 1 hour by default
and are not checked against the stamp, so a host with bearer or JWT tokens ends them in
`OnBlockChanged` or in its refresh flow.

## 8. Results and errors

| Case | Result |
|---|---|
| ID not in the filter, ID not canonical or does not convert, user deleted | `NotFound()` |
| No confirmed address for a reset | `Rejected("identity.reset.no_address")` |
| Block saved | `Success()` (Q11) |
| `IdentityResult` error `ConcurrencyFailure` | `Conflict()` |
| `DuplicateUserName`, `DuplicateEmail` | `Invalid({ user_name: key })` or `Conflict("email in use")` |
| `InvalidUserName`, other validator errors | `Invalid` with the field key when the error maps to one, else `Rejected(description)` |
| A field value that does not convert to the member type | `Invalid({ key: "identity.field.type" })` (should not happen after the #8 checks) |
| A host callback throws | `AdminIdentityCallbackException(callbackName, innerTypeName)`: no inner exception, no host message, no `Data`; #8 logs and audits it |
| `UserManager` or the host store throws | the exception goes out; #8 logs and audits it |

- **Why the wrap.** #8 logs a store exception as it is (users plan section 9). A mailer exception
  can hold the link with the token in its message, in an inner exception or in `Data`. The store
  catches every exception of a callback and throws the wrapper. An `OperationCanceledException`
  for the call's own token goes out as it is (it holds no host text). The store does not log the
  original exception either; a host that needs it logs it inside its own callback.
- The `UserManager` calls that run while a token exists are only the generate calls; a token
  that a generate call makes is not in its own exception. So only the callbacks need the wrap.
- `IdentityError.Description` can name the user name or the email. It goes only into
  `AdminUserResult.Message`, which #8 shows to the admin and never audits or logs (users plan
  section 10).
- Strings (message keys) come from a small resource class in the package, registered with
  `Type.UseStrings<AdminIdentityStrings>()` by the registration.

## 9. Blocked state

- `IsBlocked = LockoutEnabled && LockoutEnd >= BlockedFrom`, with `BlockedFrom = 9999-01-01T00:00Z`
  (a constant). A short lockout after failed sign-ins is not "blocked"; it shows in the
  `lockout_end` field.
- The `Blocked` list filter is the same predicate as an expression.
- Why not `== DateTimeOffset.MaxValue`: Npgsql maps `DateTimeOffset.MaxValue` to `infinity`, and a
  provider can round the last ticks. The test reads back a blocked user from PostgreSQL and checks
  both the predicate in SQL and the value in .NET (risk R2).
- A host that blocks users in its own code with `LockoutEnd = MaxValue` sees them as blocked in
  the admin, too.

## 10. Registration and start checks

```csharp
builder.Services.AddIdentityCore<AppUser>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.AddAdminKit(o => o.UseNpgsql(cs))
    .AddIdentityUsers<AppUser>("customer", filter: u => u.Kind == "customer", configure: o =>
    {
        o.Type.DisplayName = "Customers";
        o.CreatedAt = u => u.CreatedAt;
        o.SendEmailChangeConfirmation = (c, ct) => c.Services
            .GetRequiredService<AppMailer>().SendEmailChangeAsync(c.User, c.NewEmail, c.Token, ct);
        o.NotifyOldEmail = (c, ct) => c.Services
            .GetRequiredService<AppMailer>().SendEmailChangeNoticeAsync(c.OldEmail, ct);
        o.SendPasswordReset = (c, ct) => c.Services
            .GetRequiredService<AppMailer>().SendPasswordResetAsync(c.ConfirmedEmail!, c.Token, ct);
    })
    .AddIdentityUsers<AppUser>("partner", filter: u => u.Kind == "partner",
        configure: o => o.Type.DisplayName = "Partners");
```

`AddIdentityUsers` calls `AddUserStore<AdminIdentityUserStore<TUser, TKey>>(key, t => ...)`. Inside:
add the Identity fields, run `configure`, check the options, compile the settings, set
`t.NotifiesOldEmail = NotifyOldEmail != null`, mask `t.Capabilities`, and register the settings as
a keyed singleton. The #8 checks (V20 to V26) then run on `t` as for any store.

Capability mask (intersected with a `Type.Capabilities` value that the host set in `configure`):

| Capability | Offered when |
|---|---|
| `EditProfile` | always |
| `ChangeEmail` | `SendEmailChangeConfirmation` is set, and `NotifyOldEmail` is set or `SkipOldEmailNotice = true` |
| `ResetPassword` | `SendPasswordReset` is set |
| `Block` | on by default; the start fails (I11) when the host store has no lockout or no security stamps, and the message names `o.Type.Capabilities` as the way to turn `Block` off |

A flag that the host turns on in `Type.Capabilities` without what it needs fails the start (I6,
I10), so a host cannot turn on an action that does nothing.

Start checks. I1 to I7, I10 and I12 throw at the call (`ArgumentException` or
`InvalidOperationException`), because `configure` runs at once. I8, I9 and I11 need the built
container: they resolve `UserManager<TUser>` once in a scope on start and run with the #8 checks
in one `OptionsValidationException`.

| # | Check |
|---|---|
| I1 | `filter` is null (the parameter is required; there is no overload without it) |
| I2 | `configure` is null |
| I3 | `MapField` key not in `Type.Fields`, mapped twice, or a field of `Type.Fields` that is not built-in and has no mapping |
| I4 | Mapping is not a plain member access on `TUser`, or an editable field's member has no public setter |
| I5 | Member type does not match the field kind (section 6) |
| I6 | `Type.Capabilities` has `ChangeEmail` without `SendEmailChangeConfirmation`, or `ResetPassword` without `SendPasswordReset` |
| I7 | `configure` set `Type.NotifiesOldEmail` by hand (it must come from `NotifyOldEmail`) |
| I8 | `UserManager<TUser>` is not registered (no `AddIdentity` or `AddIdentityCore<TUser>`), or `SupportsQueryableUsers` is false (Q5) |
| I9 | `IdentityOptions.Tokens.ChangeEmailTokenProvider` (with ChangeEmail) or `PasswordResetTokenProvider` (with ResetPassword) is not in `IdentityOptions.Tokens.ProviderMap` (no `AddDefaultTokenProviders`) |
| I10 | `ChangeEmail` on, without `NotifyOldEmail` and without `SkipOldEmailNotice = true` |
| I11 | `Block` on, and `SupportsUserLockout` or `SupportsUserSecurityStamp` is false |
| I12 | The filter reads a member of `TUser` that the store writes: the member of an editable field (built-in or mapped), or one of `UserName`, `NormalizedUserName`, `NormalizedEmail`, `PhoneNumber`, `PhoneNumberConfirmed`, `LockoutEnabled`, `LockoutEnd`, `AccessFailedCount`, `SecurityStamp`, `ConcurrencyStamp`. An expression visitor collects every member access on the filter's parameter (also inside a lambda of a navigation, for example `u.Roles.Any(...)`: `Roles` is read, not written). A navigation is never written by the store, so a role filter passes |

The filter itself cannot be checked (two keys with overlapping filters show one user in both
types). The guide says: the filters of one `TUser` must not overlap, and `u => true` is only for a
`TUser` with one type.

## 11. Tests

New project `tests/AdminKit.Identity.Tests` (xUnit), with the existing Testcontainers PostgreSQL
fixture pattern (`tests/AdminKit.IntegrationTests/Infrastructure/PostgresFixture.cs`). Test model:
`TestAppUser : IdentityUser` with `Kind` (`customer`, `partner`), `Country`, `CreatedAt`, and an
`IdentityDbContext<TestAppUser>` in schema `app`, created with `EnsureCreated`. Two registrations,
`customer` and `partner`, over the same `UserManager<TestAppUser>`. An `int` key model and a
`Guid` key model cover the `TKey` overload. A `TimeProvider` fake drives lockout times. Synthetic
data only (`example.com`).

Store tests (resolve the keyed store in a new scope, as #8 does):

- **Cross-type IDOR** (one test per member): the customer store returns `null` from `FindAsync`
  for a partner ID; `SearchAsync` never returns a partner (by name, by email, by exact ID text);
  each write (`UpdateProfileAsync`, `RequestEmailChangeAsync`, `SendPasswordResetAsync`,
  `SetBlockedAsync` true and false) returns `NotFound`, changes no partner column (row compared
  before and after) and calls no callback.
- **Filter on custom `Search`** (finding 2): a `Search` that returns `userManager.Users` (all
  types) still gives only customers.
- **No write leaves the type** (finding 2, round 2): I12 fails the start for each written member
  in the filter (`u => u.Kind == "customer"` with `Kind` editable; `u => u.LockoutEnd == null`;
  `u => u.UserName != null`); a filter on `Kind` with `Kind` read-only starts.
- **Navigation filter** (round 2): a `partner` type with a role filter over a navigation
  (`TestAppUser.UserRoles`, `u => u.UserRoles.Any(r => r.RoleId == partnerRoleId)`) starts; list
  and `FindAsync` return only partners; a profile edit, a change email request, a password reset,
  a block and an unblock of a partner all succeed (the navigation is not loaded on the tracked
  entity); a customer ID through the partner type is not found.
- **Canonical IDs** (finding 5): for an `int` key, `0x1A`, `#1A`, `+26`, `026`, ` 26` give not
  found and `26` finds the user; for a `Guid` key, braces and upper case give not found; IDs over
  200 characters give not found.
- Search: prefix on user name and email, exact ID, `%` and `_` in the text match only literally.
- Paging: stable order across pages with equal names, `TotalCount` and `HasMore`,
  `CountTotal = false` gives `HasMore` from the extra row, `PageSize` 1 and 100.
- Filters and sort: `Blocked` true/false/null, Boolean and Choice field filters, each sort key.
- Fields: values per kind from the built-ins and a mapped property; `int` widened to `long`;
  `phone_number` is read-only by default.
- Profile edit: one save for two changed fields; user name change updates the stamp and the
  normalized name; duplicate user name → `Invalid`; stale `Version` → `Conflict`; a host-editable
  phone clears `PhoneNumberConfirmed` and updates the stamp.
- Change email: the callback gets a token that `ChangeEmailAsync` accepts; the email is not
  changed before that; email in use → `Conflict` without the callback; `NotifyOldEmail` is called
  with no token in its context. Registration (finding 3): without `NotifyOldEmail` and without
  `SkipOldEmailNotice` the start fails (I10); with `SkipOldEmailNotice` the capability is on and
  `NotifiesOldEmail` is false; without the sender there is no `ChangeEmail` capability.
- Password reset (finding 3): the callback token works with `ResetPasswordAsync`; a user with an
  unconfirmed email and an unconfirmed phone → `Rejected` and no callback; the context has only
  confirmed addresses.
- Block: `IsBlocked` true after a reload from PostgreSQL; `SignInManager.CheckPasswordSignInAsync`
  returns `IsLockedOut`; the stamp changed; repeat → `Conflict`; unblock resets `LockoutEnd` and
  `AccessFailedCount`; a short lockout (failed sign-ins) is not "blocked"; `OnBlockChanged` runs
  after the save, and a throw there leaves the block saved.
- **Block capability** (finding 4): a host store without `IUserLockoutStore`, and one without
  `IUserSecurityStampStore` (both queryable, in memory), fail the start with `Block` on (I11) and
  start with `Block` turned off in `Type.Capabilities`. A profile edit of the user name on the
  store without stamps uses `UpdateAsync` and does not throw.
- **Block ends sessions**: a small host in the test project (WebApplicationFactory) with Identity
  cookies, `ValidationInterval = TimeSpan.Zero` and one protected endpoint. Sign in the user, get
  200; block through the store; the same cookie now gets 401. Unblock: the old cookie stays
  refused (new stamp), a new sign-in works.
- **Tokens never surface** (finding 1): each callback (`SendEmailChangeConfirmation`,
  `SendPasswordReset`, `NotifyOldEmail`, `OnBlockChanged`) throws an exception whose message,
  inner exception and `Data` contain the token (or, for the two without a token, a marker text).
  The store throws `AdminIdentityCallbackException` with the callback name and the original type
  name, no inner exception, and a message without the token. A test logger provider over all
  categories, every `AdminUserResult` and every exception message during the change email and
  reset tests contain neither the token nor the URL-encoded token. A reflection test checks that
  no public type of the package has a member that returns a token outside the callback contexts.
- Cancellation: a cancelled token before the save → nothing saved; a cancel in a callback goes
  out as `OperationCanceledException`.
- Start checks: one test per row I1 to I12.

Host level, in `tests/AdminKit.IntegrationTests` after #8 PR 2 and PR 3 merge (PR 2 of this plan):
a `Scenario` `identity-users` in the test host; the #8 cross-type row runs with the Identity store
(`/users/customer/<partner id>` gives not found, a block of that ID changes nothing); a callback
that throws with a token gives a log and an audit row without the token.

## 12. Public API

`AdminKit.Identity`: `AdminKitBuilderIdentityExtensions` (two `AddIdentityUsers` overloads),
`AdminIdentityUserOptions<TUser>`, `AdminIdentityEmailChangeContext<TUser>`,
`AdminIdentityEmailChangeNoticeContext<TUser>`, `AdminIdentityPasswordResetContext<TUser>`,
`AdminIdentityBlockContext<TUser>`, `AdminIdentityCallbackException`.

No change to the #8 public types (`AdminKit.Abstractions`, `AdminKit`).

Internal: `AdminIdentityUserStore<TUser, TKey>`, `AdminIdentityTypeSettings<TUser>`, the field map,
the filter member visitor, `AdminIdentityStrings`.

## 13. Docs

- ADR-0008 and ADR-0007 amendments (Q1, Q3), ADR-0007 consequence line: "`AdminKit.Identity`
  takes a required per-type filter".
- `docs/architecture.md` "Packages" and "App users": the third package.
- Module guide "User stores": an "ASP.NET Core Identity" part (registration, filter rule and
  overlap, field mapping and I12, senders and confirmed addresses, the old-address notice and its
  opt-out, how sessions end with the 5-minute recommendation and the 1-hour bearer token default,
  callback exceptions and token handling).
- `README.md` package list, `CHANGELOG.md` `[Unreleased]`, the sample host with one Identity type.

## 14. Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | A filter that is too wide (or `u => true` on a shared table) shows users of another type | Filter is required with no default; guide rule; cross-type tests; the filter is applied to every query and to the result of a custom `Search`; I12 makes the filter independent of every member the store writes |
| R2 | `LockoutEnd = MaxValue` round-trip (Npgsql `infinity`, other providers round) | `BlockedFrom` threshold, not equality; read-back test on PostgreSQL |
| R3 | Sessions stay open after a block until the host's stamp check; bearer tokens are not checked against the stamp | Stamp update in the same save; the guide states the interval effect, recommends 5 minutes or less and names the 1-hour bearer default; `OnBlockChanged` hook |
| R4 | `UserManager` ignores the token; a slow host store runs past the timeout | Cancellation checks before each step and the save; #8 `WaitAsync` and late scope disposal |
| R5 | A token leaks through a host callback | The store wraps callback exceptions without their text; the package never logs or returns a token; a host callback that logs the token itself is outside AdminKit's control (context docs, guide) |
| R6 | An admin takes over an account through an address | No admin edit of email, phone or confirmation flags by default (Q7); reset only to confirmed addresses; old-address notice required unless the host opts out |
| R7 | The email uniqueness check tells the admin that an address exists on another type | Only "email in use", no user or type; Identity enforces the same uniqueness on save |
| R8 | `TypeConverter` for `TKey` and expression compilation are not trim-safe | The package is not marked trimmable (like `AdminKit`); noted in the guide |
| R9 | The #8 contract changes in review (PR 1 not pushed yet) | Code starts only after #8 PR 1 merges; the revision log records changes |
| R10 | The list loads full user rows (no projection) | Small rows, page size at most 100; a projection later if a host needs it |

## 15. Decisions (plan review round 1)

| # | Question | Decision |
|---|---|---|
| Q1 | ADR-0008 says `AdminKit.Identity` references `AdminKit.Abstractions` only, but `AdminKitBuilder` and EF Core async are in `AdminKit` | Reference `AdminKit`; PR 1 amends ADR-0008, and ADR-0007 ("for any `TUser`" becomes `IdentityUser<TKey>`) |
| Q2 | `AdminIdentityUserStore<TUser, TKey>` public or internal | Internal sealed in 0.1: no registration without a filter, smaller API |
| Q3 | Constraint `TUser : IdentityUser<TKey>` or any `TUser` through the `UserManager` getters | `IdentityUser<TKey>` (covers custom subclasses): search, filter and sort need members in expressions. Other models write their own store |
| Q4 | A role or claim filter next to the expression | Expression only in 0.1. A host maps a role through a navigation in the expression |
| Q5 | Limited mode for stores without `IQueryableUserStore` | Dropped: the start fails (I8). Limited mode was a second filter path for a rare host |
| Q6 | `user_name` editable | Yes, through the validators and with a stamp update when the store has stamps. A host can make it read-only in `configure` |
| Q7 | Admin can set `EmailConfirmed`, `PhoneNumber` or `PhoneNumberConfirmed`, or turn off `TwoFactorEnabled` | No by default: each is an account-takeover path. Read-only fields; a host that makes the phone editable gets the confirmation reset and the guide warning |
| Q8 | `PendingEmail` for Identity users | Null in 0.1 (Identity has no pending email) |
| Q9 | Unblock leaves `LockoutEnabled = true` also for a user that had `false` before | Yes (safer default; Identity's `AllowedForNewUsers` is `true`) |
| Q10 | `CountTotal` default | `true`; a host with a large user table sets `false` |
| Q11 | How the admin sees the real session check interval of a block | Only in the guide (plan review round 3, option (b)): no message on the block result, no public API change. A message path can come later as an additive member |

## 16. PR split

Code starts after #8 PR 1 merges (the contract and `AddUserStore`). The `release.yml`
package-count fix is a separate PR before this work.

1. **PR 1: package and reads.** `src/AdminKit.Identity` project, ADR-0008 and ADR-0007
   amendments; `AddIdentityUsers` overloads, options, start checks I1 to I12; field mapping and
   the filter member visitor (I12, with the navigation filter start test); canonical ID conversion; `FindAsync` and `SearchAsync` (filter,
   lookup by ID, search with the filter on custom results, paging, sort, blocked predicate); test
   project with the PostgreSQL fixture; cross-type read tests; `PublicAPI.Unshipped.txt`;
   `CHANGELOG.md`.
2. **PR 2: writes.** Profile edit, change email, password reset, block and unblock; the filter
   navigation filter write tests; callbacks and `AdminIdentityCallbackException`;
   result mapping and strings; the session test host; cross-type write tests; token and callback
   exception tests; the host-level scenario (after #8 PR 2 and PR 3 merge; if they are not merged
   yet, the host-level scenario moves to a PR 3); guide, architecture, README, sample. Closes #9.

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry, `PublicAPI.Unshipped.txt`
lines.

## Revision log

- Round 1: first version for plan review.
- Round 2 (plan review CHANGES, 1 🔴, 3 🟠, 1 🟡): host callback exceptions are wrapped in
  `AdminIdentityCallbackException` without their text, with a test that throws with the token
  (sections 4, 8, 11); start check I12 for editable members that the filter reads, the compiled
  filter before every save, the filter on custom `Search` results (sections 5, 7, 10); phone
  number read-only by default, reset only to confirmed addresses, old-address notice required
  unless `SkipOldEmailNotice` (sections 6, 7, 10); `Block` only with lockout and security stamps
  (I11), and the same stamp rule for a profile edit (section 7); canonical ID form only
  (section 5). The block dialog shows the real stamp check interval (Q11), and the guide
  recommends 5 minutes or less and names the 1-hour bearer token default. Limited mode removed
  (Q5). Q1 to Q10 recorded as decisions; Q11 added. The `release.yml` fix moved out of this plan.
- Round 3 (plan review round 2 CHANGES, 1 🟠): the filter check before the save is removed (it
  refused every write with a filter over a navigation, such as roles); I12 now fails the start
  when the filter reads any member that the store writes, so no save can move a user out of its
  type (sections 7, 10); the filter on custom `Search` results stays; test with a role filter
  over a navigation where every write succeeds (section 11). Q11: the interval goes into the
  success message of the block, no new `AdminKit.Abstractions` interface.
- Round 4 (plan review round 3 CHANGES, 1 🟠): the block result carries no message, because
  `AdminUserResult.Success()` and `AdminActionResult.Success` have no message member. The
  interval is stated only in the guide (option (b)); the "Block message" test is removed
  (sections 1, 7, 8, 11, 15, 16).
- PR 1 (implementation, package and reads). Deviations from the text above:
  - The callback option properties (`SendEmailChangeConfirmation`, `NotifyOldEmail`,
    `SkipOldEmailNotice`, `SendPasswordReset`, `OnBlockChanged`) and their four context types
    are in PR 1, because the start checks I6, I9 and I10 read them. No store code calls them
    until PR 2. `AdminIdentityCallbackException` and `AdminIdentityStrings` stay in PR 2.
  - The store implements only `IAdminUserStore` in PR 1. The registration sets
    `Type.Capabilities` to the capability mask of section 10 intersected with what the store
    implements, so the type is read-only until PR 2. The start checks I6, I9, I10 and I11 run on
    the mask before that intersection, so the start behavior is final from PR 1 (for example a
    host store without lockout fails the start while `Block` is on).
  - I1 to I7, I10 and I12 are collected while `configure` runs inside `AddUserStore` and thrown
    after it returns, as one `InvalidOperationException` that lists every failed rule (not one
    exception per rule, and not wrapped by `AddUserStore`). I1 and I2 are
    `ArgumentNullException`. An exception from the host's `configure` is wrapped by
    `AddUserStore` (inner exception), as for any store.
  - The labels of the built-in fields are plain English text in PR 1; PR 2 moves them to
    `AdminIdentityStrings`.
  - The `release.yml` package count (now three) is in this PR, not in an own PR before it.
  - The new test project `tests/AdminKit.Identity.Tests` is a step of `scripts/check.sh`; CI runs
    it through `dotnet test AdminKit.slnx`.
  - The test host registers an `EphemeralDataProtectionProvider`: `AddDefaultTokenProviders`
    makes `UserManager` resolve Data Protection, and the default key ring (keys in the user
    profile) blocked a local test run with no timeout.
- PR 1 review round 1: a member is a SQL sort or filter key only when the database can store it
  (a field, or a property with a setter of any visibility). A computed `DisplayName` shows as
  the name, and `display_name` sorts by `NormalizedUserName`; a `Sortable` or `Filterable`
  mapped field on a computed property fails the registration (I4). The I12 visitor also sees
  `EF.Property(u, "Name")`; a name that is not a constant fails I12. A custom `Search` that
  returns null throws `InvalidOperationException`, which AdminKit logs and audits as a store
  failure (users plan, section 9).
- PR 2 (implementation, writes). Deviations from the text above:
  - The start checks I8, I9 and I11 read the Identity `IUserStore<TUser>` (and
    `IServiceProviderIsService` for the `UserManager<TUser>` registration), not a resolved
    `UserManager<TUser>`. The `UserManager` constructor builds the token providers, which resolve
    Data Protection, and AdminKit's Data Protection setup reads `IOptions<AdminKitOptions>`, which
    the start checks validate: in a real host with `AddDefaultTokenProviders` this recursed until
    the process crashed. The PR 1 tests did not see it because their host replaces Data
    Protection. `UserManager.Supports*` are the same `Store is I...Store` checks, so the rules do
    not change. Regression test: a Data Protection provider that throws when resolved.
  - The guide is its own page, `docs/identity.md`; the "User stores" part of `docs/modules.md`
    links to it (section 13 put the part inside the module guide).
  - Message keys: `identity.field.type`, `identity.field.not_editable` (a change of a field that
    is not editable), `identity.user_name.duplicate`, `identity.user_name.invalid`,
    `identity.email.same` (the change email to the current address; section 7 step 1 named no
    key), `identity.email.in_use` and `identity.reset.no_address`. `DuplicateEmail` from a save
    maps to `Conflict("identity.email.in_use")`. The labels of the built-in fields are the keys
    `identity.field.<key>`. The registration calls `Type.UseStrings<AdminIdentityStrings>()`
    before `configure`; a host that sets its own strings copies the `identity.*` keys.
  - The email-in-use check runs only when `IdentityOptions.User.RequireUniqueEmail` is on, as
    section 7 says; with the Identity default (off) an address in use is accepted, and the test
    pins it.
  - There is no token check between `SendEmailChangeConfirmation` and `NotifyOldEmail`: a sent
    confirmation is always followed by the notice.
  - The session test host is a minimal `WebApplication` on `TestServer`
    (`Microsoft.AspNetCore.TestHost`, test only), not `WebApplicationFactory`; the block goes
    through the AdminKit store of a separate container on the same database.
  - Sample (after #10 merged): the type `member` over its own `MemberDbContext` (schema
    `members`) with `u => true`, an editable mapped `country` field and a sample mailer that logs
    no token; `docs/getting-started.md` fills its "ASP.NET Core Identity" section. A sample host
    test lists the seeded members; it also starts a host with token providers and persisted Data
    Protection keys, the setup of the start crash above.
  - PR 2 review round 1: I4 also fails an editable field (built-in or mapped) on an
    account-security member: `Id`, `Email`, `NormalizedEmail`, `EmailConfirmed`,
    `PhoneNumberConfirmed`, `PasswordHash`, `SecurityStamp`, `ConcurrencyStamp`,
    `TwoFactorEnabled`, `LockoutEnabled`, `LockoutEnd`, `AccessFailedCount`,
    `NormalizedUserName`. `UserName` and `PhoneNumber` stay allowed (Q6, section 6). The sample,
    the guide and getting-started send a reset only to `ConfirmedEmail` or `ConfirmedPhoneNumber`.
  - `CheckPasswordSignInAsync` in the store block test is `UserManager.IsLockedOutAsync` (the
    check that `SignInManager` makes); the session test does a real `PasswordSignInAsync` that is
    refused while the user is blocked.
