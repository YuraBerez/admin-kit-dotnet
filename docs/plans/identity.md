# Implementation plan: ASP.NET Core Identity adapter (#9)

- Issue: #9 (ASP.NET Core Identity adapter, package `AdminKit.Identity`)
- Status: round 1, for plan review. No code yet. Q1 to Q10 (section 15) are open questions with a
  recommendation each.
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
| `AdminIdentityUserStore<TUser, TKey>`: the read interface and the four capability interfaces of #8 over `UserManager<TUser>` | Stores for user models that do not derive from `IdentityUser<TKey>` (Q3) |
| A required per-type filter on every query and every lookup by ID | A role or claim filter (Q4) |
| `AdminKitBuilder.AddIdentityUsers<TUser>(key, filter, configure)` and the `TKey` overload | The confirmation endpoints of the host (the link in the email calls `ChangeEmailAsync` and `ResetPasswordAsync` in the host's own app) |
| Built-in profile fields from `IdentityUser<TKey>` and custom properties through field mappings | Edit of `EmailConfirmed`, `TwoFactorEnabled`, roles or claims (Q6, Q7) |
| Change email and password reset through Identity tokens and host sender callbacks | Sending email. The host sends every message |
| Block and unblock through lockout and the security stamp | Revocation of host refresh tokens (host callback `OnBlockChanged`, section 7) |
| Tests against a real Identity store (EF Core + PostgreSQL, Testcontainers) | Pages, permissions, audit (all in #8) |
| Sample host: one Identity user type | |

## 2. Package and dependencies

```text
src/AdminKit.Identity/
  AdminKit.Identity.csproj         FrameworkReference Microsoft.AspNetCore.App; ProjectReference AdminKit (Q1)
  AdminIdentityUserStore.cs        internal sealed store (Q2)
  AdminIdentityUserOptions.cs      public options for one user type
  AdminIdentityFieldMap.cs         internal: compiled field mappings
  AdminIdentityCallbacks.cs        public callback context types
  AdminKitBuilderIdentityExtensions.cs
  PublicAPI.Shipped.txt / PublicAPI.Unshipped.txt
tests/AdminKit.Identity.Tests/     store tests on PostgreSQL (section 11)
```

- `UserManager<TUser>`, `IdentityUser<TKey>`, `IdentityOptions` and the token providers are in the
  shared framework (`Microsoft.AspNetCore.Identity`, `Microsoft.Extensions.Identity.Core`,
  `Microsoft.Extensions.Identity.Stores`, checked in `Microsoft.AspNetCore.App` 10.0). The package
  adds **no NuGet package**.
- **Reference to `AdminKit` (Q1).** ADR-0008 says "`AdminKit.Identity`: `AdminKit.Abstractions`
  only". But `AdminKitBuilder` and `AddUserStore<TStore>` are in `AdminKit` (users plan section
  4), and the registration in issue #9 is an extension method on `AdminKitBuilder`. Also, async
  `Count` and `ToList` on `UserManager.Users` need EF Core (`EntityFrameworkQueryableExtensions`),
  which comes with `AdminKit` (ADR-0003). A host that uses this package always references
  `AdminKit`, so the reference adds no package to the host. PR 1 amends ADR-0008:
  "`AdminKit.Identity`: `AdminKit` (and through it `AdminKit.Abstractions` and EF Core)".
- Test-only packages (not shipped): `Microsoft.AspNetCore.Identity.EntityFrameworkCore` (the EF
  Core Identity store) and the existing `Testcontainers.PostgreSql`, `Npgsql.EntityFrameworkCore.PostgreSQL`.
- Packing: the project is under `src/`, so `Directory.Build.props` packs it with XML docs, the
  public API analyzers and package validation. `release.yml` has a step "Exactly one package";
  `src/` already packs two (`AdminKit`, `AdminKit.Abstractions`). PR 1 changes the step to check
  the expected list of package IDs (risk R8).

## 3. Concepts

```text
builder.AddIdentityUsers<AppUser>("customer", filter: u => u.Kind == "customer", configure: o => ...)
   │ adds the Identity fields, runs configure(o), checks the options (I1 to I9)
   │ masks the capabilities: ChangeEmail only with a confirmation sender, ResetPassword only with a reset sender
   │ AddKeyedSingleton<AdminIdentityTypeSettings<AppUser>>("customer", compiled settings)
   ▼
builder.AddUserStore<AdminIdentityUserStore<AppUser, string>>("customer", t => ...)     (#8)
   ▼  per store call, in the #8 child scope:
AdminIdentityUserStore<AppUser, string>([ServiceKey] key, UserManager<AppUser>, settings[key], TimeProvider)
   │ base query = userManager.Users.Where(filter)          (every read and every write starts here)
   ▼
UserManager<AppUser>  →  host IUserStore (EF Core, or other)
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
    /// Pass u => true only when all users of TUser are of this one type.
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

    /// Replaces the default search (section 5). Gets the filtered query and the trimmed text.
    public Func<IQueryable<TUser>, string, IQueryable<TUser>>? Search { get; set; }

    /// Required for the ChangeEmail capability: sends the confirmation to the new address.
    public Func<AdminIdentityEmailChangeContext<TUser>, CancellationToken, Task>?
        SendEmailChangeConfirmation { get; set; }

    /// Optional: tells the old address that a change was requested. Sets NotifiesOldEmail.
    public Func<AdminIdentityEmailChangeNoticeContext<TUser>, CancellationToken, Task>?
        NotifyOldEmail { get; set; }

    /// Required for the ResetPassword capability: sends the reset message.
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
// AdminIdentityPasswordResetContext<TUser>:   Services, User, Token.
// AdminIdentityBlockContext<TUser>:           Services, User, Blocked.
```

- The contexts are `sealed class` with `init` properties (the #8 rule), so a later property is not
  a break. The admin's reason is not in a context: it is for the audit, not for the user.
- `AdminIdentityUserStore<TUser, TKey>` is `internal sealed` (Q2). `AddUserStore<TStore>` reads the
  capability interfaces from `typeof(TStore)`; an internal type argument from another assembly is
  allowed. A direct `AddUserStore<...>` call is not possible, so no host can register the store
  without a filter.
- The store implements `IAdminUserStore`, `IAdminUserProfileStore`, `IAdminUserEmailStore`,
  `IAdminUserPasswordStore` and `IAdminUserBlockStore`. The registration sets
  `Type.Capabilities` to mask the ones that have no sender (section 8).

## 5. Reads: filter, lookup by ID, search, paging

**Base query.** Every member starts from `userManager.Users.Where(filter)`. There is no other path
to a user: no member calls `FindByIdAsync`, `FindByEmailAsync` or `FindByNameAsync` on the
queryable path.

**Lookup by ID** (`FindAsync` and the first step of every write):

1. Convert the string ID to `TKey` with the invariant `TypeConverter` of `TKey` (the conversion
   that Identity's `UserStoreBase.ConvertIdFromString` uses). A value that does not convert, or
   that is longer than 200 characters, is "not found". No exception goes out.
2. `baseQuery.Where(u => u.Id == key)` built as an `Expression.Equal` on the `Id` member (EF
   translates it for `string`, `Guid`, `int`, `long`), then `SingleOrDefaultAsync`.
3. No row → `null` for `FindAsync`, `AdminUserResult.NotFound()` for a write. An ID of a user of
   another type is in the table but not in the filter, so it is not found, with the same result
   and the same timing as an ID that does not exist (no type oracle).

**Search** (`AdminUserQuery.Search`, trimmed, 1 to 200 characters):

- Default: `NormalizedUserName.StartsWith(n)`, `NormalizedEmail.StartsWith(n)` (with `n` from
  `userManager.NormalizeName` and `NormalizeEmail`), or `Id == key` when the text converts to
  `TKey`. Prefix match, so an index on the normalized columns (Identity creates them) can serve it.
  The value is a parameter; EF escapes `%` and `_` in `StartsWith` (test with both).
- `Search` replaces the default for a host that needs `Contains`, a phone number or a full-text
  index. It gets the **filtered** query, so it cannot widen the type.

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
Option: `CountTotal = false` skips the count, takes `PageSize + 1` and sets `HasMore` from the
extra row (for a large table). Default `true`.

**Async.** When `query.Provider is IAsyncQueryProvider` (EF Core), the store uses `ToListAsync`
and `CountAsync` with the call's token. Otherwise (an in-memory store) it uses the sync LINQ
methods; such a store has its data in memory.

**`SupportsQueryableUsers = false`** (a host `IUserStore` without `IQueryableUserStore`): the store
cannot list or filter in the database.

- `FindAsync` and the writes use `FindByIdAsync`, then the **compiled** filter on the instance.
  Not in the filter → not found.
- `SearchAsync` with search text: exact `FindByIdAsync`, `FindByEmailAsync`, `FindByNameAsync`,
  each result through the compiled filter, duplicates removed. Without search text: an empty
  list. `TotalCount` is the number found, `HasMore = false`.
- On start, the store logs one warning per user type: "limited mode, exact search only".
- The compiled filter can differ from the SQL filter in a case-sensitivity or null detail. On
  this path only the compiled filter runs, so the result is consistent for one store (Q5 asks if
  limited mode is worth the code).

## 6. Profile fields

Built-in Identity fields that the registration adds to `Type.Fields` before `configure` runs:

| Key | From | Kind | Editable | In list | Filterable | Audit values |
|---|---|---|---|---|---|---|
| `user_name` | `UserName` | Text, max 256, required | yes (Q6) | yes | no | no |
| `phone_number` | `PhoneNumber` | Phone, max 256 | yes | no | no | no |
| `phone_number_confirmed` | `PhoneNumberConfirmed` | Boolean | no | no | yes | yes |
| `two_factor_enabled` | `TwoFactorEnabled` | Boolean | no (Q7) | no | yes | yes |
| `lockout_end` | `LockoutEnd` | DateTime | no | no | no | yes |
| `access_failed_count` | `AccessFailedCount` | Integer | no | no | no | yes |

- The #8 built-in values come from Identity: `Id` (string form of `TKey`), `DisplayName`,
  `Email`, `EmailConfirmed`, `IsBlocked` (section 9), `CreatedAt` and `LastSignInAt` (mapped or
  null). `PendingEmail` is always null: Identity keeps a pending change only in the token (Q8).
  `Version` is `ConcurrencyStamp`.
- `email` is reserved in #8. The email changes only through the change email flow (section 7).
- **Custom properties.** The host adds an `AdminUserField` to `Type.Fields` and maps it:

  ```csharp
  o.Type.Fields.Add(new AdminUserField { Key = "country", Label = "Country",
      Kind = AdminUserFieldKind.Choice, Editable = true, ShowInList = true, Filterable = true,
      AuditValues = true, Choices = [...] });
  o.MapField("country", u => u.Country);
  ```

  The mapping must be a plain member access on `TUser` (property or field, one level). For an
  editable field the member must have a public setter. The value type must match the kind
  (`users.md` section 3, "Value types by kind"); `int` and `short` widen to `long`, `DateTime`
  (UTC) to `DateTimeOffset`. Checks I3 to I5 (section 10).
- Values: one compiled getter per field, run on the loaded entity. The list loads the entity
  rows (no projection): the Identity user row is small, and a projection per field set is extra
  code (ponytail).

## 7. Writes

Every write runs in this order: lookup by ID through the filter (section 5) → checks → change →
one save → callbacks after the save. `UserManager` methods take no `CancellationToken` (they use
`UserManager.CancellationToken`), so the store calls `ThrowIfCancellationRequested` before each
step and before the save, never after the save. The #8 `WaitAsync` covers the rest (users plan
section 9).

**Profile edit** (`UpdateProfileAsync`):

1. `Version` set and not equal to `ConcurrencyStamp` → `Conflict`.
2. Set each changed mapped member on the tracked entity. `user_name` changed or `phone_number`
   changed → `PhoneNumberConfirmed = false` for a phone change, then
   `UpdateSecurityStampAsync(user)`. Otherwise `UpdateAsync(user)`. Both run
   `UpdateUserAsync`: user validators (unique name and email), normalized names, one
   `IUserStore.UpdateAsync`, one save with the `ConcurrencyStamp` check.
3. Map the `IdentityResult` (section 8).

The setters `SetUserNameAsync` and `SetPhoneNumberAsync` are not used: each one saves, so a form
with two changes would save twice and could stop between the saves.

**Change email** (`RequestEmailChangeAsync`, capability only with `SendEmailChangeConfirmation`):

1. `NewEmail` equal (normalized) to the current email → `Conflict`.
2. `IdentityOptions.User.RequireUniqueEmail` and `FindByEmailAsync(NewEmail)` returns a user →
   `Conflict` ("email in use"). This lookup is on all users of `TUser`, not only this type: an
   email is unique in the Identity table. The result does not say which user or type has it.
3. `token = GenerateChangeEmailTokenAsync(user, NewEmail)`. Nothing is saved; the email changes
   only when the user opens the link and the host calls `ChangeEmailAsync(user, newEmail, token)`.
4. `SendEmailChangeConfirmation(context)`, then `NotifyOldEmail(context)` when set and the user
   has an email. A throw goes out to #8 (logged and audited as `failed` with the exception type).
5. `Success()`. The token stays in the store method and in the callback; it is not in a log, a
   result, an exception message of the store or a field.

**Password reset** (`SendPasswordResetAsync`, capability only with `SendPasswordReset`):

1. The user has no email and no phone number → `Rejected` with the message key
   `identity.reset.no_address`. The host callback can also send by another channel.
2. `token = GeneratePasswordResetTokenAsync(user)`, then `SendPasswordReset(context)`, then
   `Success()`. No password change and no session change: the user changes the password through
   the host's reset page (`ResetPasswordAsync`, which updates the security stamp).

**Block and unblock** (`SetBlockedAsync`):

1. Block: already blocked → `Conflict` (the #8 rule for a repeated block). Else set
   `LockoutEnabled = true` (without it, `SignInManager` ignores `LockoutEnd`) and
   `LockoutEnd = DateTimeOffset.MaxValue`, then `UpdateSecurityStampAsync(user)`: one save, and
   the new stamp makes the host's security stamp validation refuse the old cookies and tokens.
2. Unblock: not blocked → `Conflict`. Else `LockoutEnd = null`, `AccessFailedCount = 0`,
   `UpdateSecurityStampAsync(user)`. `LockoutEnabled` stays `true` (Q9).
3. After the save: `OnBlockChanged(context)` when set (for example the host revokes refresh
   tokens). A throw there goes out to #8 as `failed`, but the block is saved: the guide says the
   callback must be idempotent, and the admin can block again (Conflict tells "already blocked").

**How sessions end.** The stamp change ends a cookie session at the next stamp check of the host:
`SecurityStampValidatorOptions.ValidationInterval` (Identity default 30 minutes). A host with JWT
access tokens ends sessions when its refresh flow checks the stamp or the lockout. AdminKit cannot
force this; the guide states the two host settings, and `OnBlockChanged` is the hook for the
rest. The block page text of #8 says "Sign-in is blocked. Open sessions end at the next session
check of the app."

## 8. Results and errors

| Case | Result |
|---|---|
| ID not in the filter, ID does not convert, user deleted | `NotFound()` |
| `IdentityResult` error `ConcurrencyFailure` | `Conflict()` |
| `DuplicateUserName`, `DuplicateEmail` | `Invalid({ user_name: key })` or `Conflict("email in use")` |
| `InvalidUserName`, other validator errors | `Invalid` with the field key when the error maps to one, else `Rejected(description)` |
| A field value that does not convert to the member type | `Invalid({ key: "identity.field.type" })` (should not happen after the #8 checks) |
| Callback or `UserManager` throws | the exception goes out (no catch); #8 logs and audits it |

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
        o.SendPasswordReset = (c, ct) => c.Services
            .GetRequiredService<AppMailer>().SendPasswordResetAsync(c.User, c.Token, ct);
    })
    .AddIdentityUsers<AppUser>("partner", filter: u => u.Kind == "partner",
        configure: o => o.Type.DisplayName = "Partners");
```

`AddIdentityUsers` calls `AddUserStore<AdminIdentityUserStore<TUser, TKey>>(key, t => ...)`. Inside:
add the Identity fields, run `configure`, check the options, compile the settings, set
`t.NotifiesOldEmail = NotifyOldEmail != null`, mask `t.Capabilities`, and register the settings as
a keyed singleton. The #8 checks (V20 to V26) then run on `t` as for any store.

Capability mask: `EditProfile` and `Block` always; `ChangeEmail` only with
`SendEmailChangeConfirmation`; `ResetPassword` only with `SendPasswordReset`. A `Type.Capabilities`
value that the host set in `configure` is intersected with this mask; a flag that needs a missing
sender fails the start (I6), so a host cannot turn on an action that does nothing.

Start checks (thrown at the call, as `ArgumentException` or `InvalidOperationException`, because
`configure` runs at once; I8 and I9 need the built container and run with the #8 checks in one
`OptionsValidationException`):

| # | Check |
|---|---|
| I1 | `filter` is null (the parameter is required; there is no overload without it) |
| I2 | `configure` is null |
| I3 | `MapField` key not in `Type.Fields`, mapped twice, or a field of `Type.Fields` that is not built-in and has no mapping |
| I4 | Mapping is not a plain member access on `TUser`, or an editable field's member has no public setter |
| I5 | Member type does not match the field kind (table in section 6) |
| I6 | `Type.Capabilities` has `ChangeEmail` without `SendEmailChangeConfirmation`, or `ResetPassword` without `SendPasswordReset` |
| I7 | `configure` set `Type.NotifiesOldEmail` by hand (it must come from `NotifyOldEmail`) |
| I8 | `UserManager<TUser>` is not registered (`IServiceProviderIsService`): the host did not call `AddIdentity` or `AddIdentityCore<TUser>` |
| I9 | `IdentityOptions.Tokens.ChangeEmailTokenProvider` (with ChangeEmail) or `PasswordResetTokenProvider` (with ResetPassword) is not in `IdentityOptions.Tokens.ProviderMap` (no `AddDefaultTokenProviders`) |

The filter itself cannot be checked (two keys with overlapping filters show one user in both
types). The guide says: the filters of one `TUser` must not overlap, and `u => true` is only for a
`TUser` with one type.

## 11. Tests

New project `tests/AdminKit.Identity.Tests` (xUnit), with the existing Testcontainers PostgreSQL
fixture pattern (`tests/AdminKit.IntegrationTests/Infrastructure/PostgresFixture.cs`). Test model:
`TestAppUser : IdentityUser` with `Kind` (`customer`, `partner`), `Country`, `CreatedAt`, and an
`IdentityDbContext<TestAppUser>` in schema `app`, created with `EnsureCreated`. Two registrations,
`customer` and `partner`, over the same `UserManager<TestAppUser>`. A `Guid` key model covers the
`TKey` overload. A `TimeProvider` fake drives lockout times. Synthetic data only (`example.com`).

Store tests (resolve the keyed store in a new scope, as #8 does):

- **Cross-type IDOR** (one test per member): the customer store returns `null` from `FindAsync`
  for a partner ID; `SearchAsync` never returns a partner (by name, by email, by exact ID text);
  each write (`UpdateProfileAsync`, `RequestEmailChangeAsync`, `SendPasswordResetAsync`,
  `SetBlockedAsync` true and false) returns `NotFound`, changes no partner column (row compared
  before and after) and calls no callback. Same with an ID that does not convert to `TKey`.
- Search: prefix on user name and email, exact ID, `%` and `_` in the text match only literally,
  custom `Search` gets the filtered query.
- Paging: stable order across pages with equal names, `TotalCount` and `HasMore`, `CountTotal =
  false` gives `HasMore` from the extra row, `PageSize` 1 and 100.
- Filters and sort: `Blocked` true/false/null, Boolean and Choice field filters, each sort key.
- Fields: values per kind from the built-ins and a mapped property; `int` widened to `long`.
- Profile edit: one save for two changed fields; user name change updates the stamp and the
  normalized name; phone change clears `PhoneNumberConfirmed`; duplicate user name → `Invalid`;
  stale `Version` → `Conflict`.
- Change email: the callback gets a token that `ChangeEmailAsync` accepts; the email is not
  changed before that; email in use → `Conflict` without the callback; `NotifyOldEmail` called
  with no token in its context; registration without the sender has no `ChangeEmail` capability.
- Password reset: the callback token works with `ResetPasswordAsync`; no address → `Rejected`.
- Block: `IsBlocked` true after a reload from PostgreSQL; `SignInManager.CheckPasswordSignInAsync`
  returns `IsLockedOut`; the stamp changed; repeat → `Conflict`; unblock resets `LockoutEnd` and
  `AccessFailedCount`; a short lockout (failed sign-ins) is not "blocked"; `OnBlockChanged` runs
  after the save, and a throw there leaves the block saved.
- **Block ends sessions**: a small host in the test project (WebApplicationFactory) with Identity
  cookies, `ValidationInterval = TimeSpan.Zero` and one protected endpoint. Sign in the user,
  get 200; block through the store; the same cookie now gets 401. Unblock: the old cookie stays
  refused (new stamp), a new sign-in works.
- **Tokens never surface**: capture every log line (a test logger provider over all categories),
  every `AdminUserResult` and every exception message during the change email and reset tests;
  none contains the token or the URL-encoded token. Also check that no public type of the package
  has a member that returns a token (reflection test over `AdminUserResult` and the store types).
- Limited mode: an in-memory `IUserStore` without `IQueryableUserStore`: exact search, the
  compiled filter on `FindAsync` and on writes (cross-type → not found).
- Cancellation: a cancelled token before the save → nothing saved.
- Start checks: one test per row I1 to I9.

Host level, in `tests/AdminKit.IntegrationTests` after #8 PR 2 and PR 3 merge (PR 2 of this plan):
a `Scenario` `identity-users` in the test host; the #8 cross-type row runs with the Identity store
(`/users/customer/<partner id>` gives not found, a block of that ID changes nothing), and an audit
row of a password reset holds no token.

## 12. Public API

`AdminKit.Identity`: `AdminKitBuilderIdentityExtensions` (two `AddIdentityUsers` overloads),
`AdminIdentityUserOptions<TUser>` (with `CountTotal`), `AdminIdentityEmailChangeContext<TUser>`,
`AdminIdentityEmailChangeNoticeContext<TUser>`, `AdminIdentityPasswordResetContext<TUser>`,
`AdminIdentityBlockContext<TUser>`.

Internal: `AdminIdentityUserStore<TUser, TKey>`, `AdminIdentityTypeSettings<TUser>`, the field map,
`AdminIdentityStrings`. No change to the #8 public types.

## 13. Docs

- ADR-0008 amendment (Q1), ADR-0007 consequence line: "`AdminKit.Identity` takes a required
  per-type filter".
- `docs/architecture.md` "Packages" and "App users": the third package.
- Module guide "User stores": an "ASP.NET Core Identity" part (registration, filter rule, field
  mapping, senders, how sessions end, limited mode).
- `README.md` package list, `CHANGELOG.md` `[Unreleased]`, the sample host with one Identity type.

## 14. Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | A filter that is too wide (or `u => true` on a shared table) shows users of another type | Filter is required with no default; guide rule; cross-type tests; the filter is part of every query, also of a custom `Search` |
| R2 | `LockoutEnd = MaxValue` round-trip (Npgsql `infinity`, other providers round) | `BlockedFrom` threshold, not equality; read-back test on PostgreSQL |
| R3 | Sessions stay open after a block until the host's stamp check | Stamp update in the same save; guide names `ValidationInterval` and the refresh flow; `OnBlockChanged` hook; UI text says "at the next session check" |
| R4 | `UserManager` ignores the token; a slow host store runs past the timeout | Cancellation checks before each step and the save; #8 `WaitAsync` and late scope disposal |
| R5 | A token leaks through a host callback that logs it or throws with it | Context XML docs and guide; the package never logs or returns it; the test checks AdminKit's own output only |
| R6 | Email uniqueness check tells the admin that an address exists on another type | Only "email in use", no user or type; the admin can see that anyway through the other type if they have its permission; acceptable (Identity enforces uniqueness on save too) |
| R7 | `TypeConverter` for `TKey` and expression compilation are not trim-safe | The package is not marked trimmable (like `AdminKit`); noted in the guide |
| R8 | `release.yml` "Exactly one package" already fails with two packages under `src/` | PR 1 changes it to the expected list of package IDs |
| R9 | The #8 contract changes in review (PR 1 not pushed yet) | This plan starts code only after #8 PR 1 merges; the revision log records changes |
| R10 | The list loads full user rows (no projection) | Small rows, page size at most 100; a projection later if a host needs it |

## 15. Open questions (recommendation first)

| # | Question | Recommendation |
|---|---|---|
| Q1 | ADR-0008 says `AdminKit.Identity` references `AdminKit.Abstractions` only, but `AdminKitBuilder` and EF Core async are in `AdminKit` | Reference `AdminKit` and amend ADR-0008. Option B (Abstractions only) needs a second registration call by the host (`AddUserStore` + an `IServiceCollection` method) and sync `Count()` on the user table |
| Q2 | `AdminIdentityUserStore<TUser, TKey>` public or internal | Internal sealed in 0.1: no registration without a filter, smaller API. Public later if a host needs to decorate it |
| Q3 | Constraint `TUser : IdentityUser<TKey>` or any `TUser` through the `UserManager` getters | `IdentityUser<TKey>` (covers custom subclasses, issue #9): search, filter and sort need members in expressions. Other models write their own store |
| Q4 | A role or claim filter next to the expression | Expression only in 0.1. A role filter cannot be one SQL query without the host's join entities; `GetUsersInRoleAsync` loads all users. A host maps a role through a navigation in the expression |
| Q5 | Limited mode for stores without `IQueryableUserStore` | Keep it (exact search, small code); else fail the start for such stores |
| Q6 | `user_name` editable | Yes, through the validators and with a stamp update. Hosts that use the user name as a login can make it read-only in `configure` |
| Q7 | Admin can set `EmailConfirmed` or turn off `TwoFactorEnabled` | No in 0.1: both are account-takeover paths (confirm an attacker's address, remove the second factor). Read-only fields |
| Q8 | `PendingEmail` for Identity users | Null in 0.1 (Identity has no pending email). A host option `PendingEmail` mapping later |
| Q9 | Unblock leaves `LockoutEnabled = true` also for a user that had `false` before | Yes (safer default; Identity's `AllowedForNewUsers` is `true`). Store the old value only if a host asks |
| Q10 | `CountTotal` default | `true`; a host with a large user table sets `false` |

## 16. PR split

Code starts after #8 PR 1 merges (the contract and `AddUserStore`).

1. **PR 1: package and reads.** `src/AdminKit.Identity` project, ADR-0008 amendment, release
   workflow package list; `AddIdentityUsers` overloads, options, start checks I1 to I9; field
   mapping; `FindAsync` and `SearchAsync` (filter, lookup by ID, search, paging, sort, blocked
   predicate, limited mode); test project with the PostgreSQL fixture; cross-type read tests;
   `PublicAPI.Unshipped.txt`; `CHANGELOG.md`.
2. **PR 2: writes.** Profile edit, change email, password reset, block and unblock; callbacks;
   result mapping and strings; the session test host; cross-type write tests; token tests; the
   host-level scenario (after #8 PR 2 and PR 3 merge; if they are not merged yet, the host-level
   scenario moves to a PR 3); guide, architecture, README, sample. Closes #9.

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry, `PublicAPI.Unshipped.txt`
lines.

## Revision log

- Round 1: first version for plan review.
