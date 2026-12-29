# ASP.NET Core Identity users

The package `AdminKit.Identity` gives a ready user store over `UserManager<TUser>` for app users
that derive from `IdentityUser<TKey>`. It implements the store contract of the users module
([User stores](modules.md#user-stores), [ADR-0007](adr/0007-user-stores-per-type.md)): list,
details, profile edit, change email, password reset, block and unblock. Admin accounts do not
use it: they use AdminKit's own sign-in.

## Registration

```csharp
builder.Services.AddIdentityCore<AppUser>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString)) // or UseSqlServer, UseSqlite
    .AddIdentityUsers<AppUser>("customer", filter: u => u.Kind == "customer", configure: o =>
    {
        o.Type.DisplayName = "Customers";
        o.CreatedAt = u => u.CreatedAt;
        o.SendEmailChangeConfirmation = (c, ct) => c.Services
            .GetRequiredService<AppMailer>().SendEmailChangeAsync(c.User, c.NewEmail, c.Token, ct);
        o.NotifyOldEmail = (c, ct) => c.Services
            .GetRequiredService<AppMailer>().SendEmailChangeNoticeAsync(c.OldEmail, ct);
        // Only to a confirmed address. One of the two can be null (for example a user with only a
        // confirmed phone number); the store calls the sender only when one is set.
        o.SendPasswordReset = (c, ct) => c.ConfirmedEmail is { } email
            ? c.Services.GetRequiredService<AppMailer>().SendPasswordResetAsync(email, c.Token, ct)
            : c.Services.GetRequiredService<AppTextSender>().SendPasswordResetAsync(c.ConfirmedPhoneNumber!, c.Token, ct);
    })
    .AddIdentityUsers<AppUser>("partner", filter: u => u.Kind == "partner",
        configure: o => o.Type.DisplayName = "Partners");
```

`AddIdentityUsers<TUser, TKey>` is the overload for a key that is not a `string` (for example
`int` or `Guid`). The Identity user store must implement `IQueryableUserStore<TUser>` (the EF
Core store does); otherwise the start fails.

`configure` runs at once. A rule that the options break throws one `InvalidOperationException`
that lists every broken rule. The rules that need the built container (Identity registered, a
queryable store, token providers, lockout support) fail the start with the other AdminKit start
checks.

## The filter

The filter is required. It selects the users of the type. The store applies it to every query,
to every lookup by ID, and again to the result of a custom `Search`. An ID of a user of another
type is "not found", with the same result as an ID that does not exist.

- The filters of one `TUser` must not overlap. Two keys with overlapping filters show one user
  in both types. AdminKit cannot check this.
- Use `u => true` only when all users of `TUser` are of this one type.
- The filter must not read a member that the store writes: the member of an editable field,
  `UserName`, `NormalizedUserName`, `NormalizedEmail`, `PhoneNumber`, `PhoneNumberConfirmed`,
  `LockoutEnabled`, `LockoutEnd`, `AccessFailedCount`, `SecurityStamp` or `ConcurrencyStamp`.
  Otherwise a write could move a user out of its type, and the registration fails. A filter on
  a read-only column (`Kind`) or on a navigation (`u => u.UserRoles.Any(r => r.RoleId == id)`)
  is correct.

## Fields

The registration adds these fields before `configure` runs. `configure` can remove or replace
them.

| Key | From | Editable |
|---|---|---|
| `user_name` | `UserName` | yes |
| `phone_number` | `PhoneNumber` | no |
| `phone_number_confirmed` | `PhoneNumberConfirmed` | no |
| `two_factor_enabled` | `TwoFactorEnabled` | no |
| `lockout_end` | `LockoutEnd` | no |
| `access_failed_count` | `AccessFailedCount` | no |

The email changes only through the change email flow. An admin cannot set `EmailConfirmed`,
`PhoneNumber`, `PhoneNumberConfirmed` or `TwoFactorEnabled`: each one is a path to take over an
account. The registration enforces it: an editable field (built-in or mapped) on `Id`, `Email`,
`NormalizedEmail`, `EmailConfirmed`, `PhoneNumberConfirmed`, `PasswordHash`, `SecurityStamp`,
`ConcurrencyStamp`, `TwoFactorEnabled`, `LockoutEnabled`, `LockoutEnd`, `AccessFailedCount` or
`NormalizedUserName` fails the start. Only `UserName` and `PhoneNumber` can be editable. If you make `phone_number` editable, the store sets `PhoneNumberConfirmed = false` and
a new security stamp on a change; confirm the new number with the user (Identity's
`ChangePhoneNumberAsync` flow) before a reset can go there.

Add a custom property with a field and a mapping:

```csharp
o.Type.Fields.Add(new AdminUserField { Key = "country", Label = "Country",
    Kind = AdminUserFieldKind.Choice, Editable = true, ShowInList = true, Filterable = true,
    Choices = [new("de", "Germany"), new("fr", "France")] });
o.MapField("country", u => u.Country);
```

The mapping is a plain member access. An editable field needs a public setter. A sortable or
filterable field needs a member that the database stores. `int` and `short` show as whole
numbers, and a UTC `DateTime` as a date and time.

A profile edit saves once: `UpdateAsync`, or `UpdateSecurityStampAsync` when the user name (or
an editable phone number) changed and the store has security stamps. Identity runs its
validators; a duplicate or invalid user name shows on the field. A stale form gives a conflict.

## Strings

The labels of the built-in fields and the store messages are keys in the package's own strings
(`identity.field.user_name`, `identity.reset.no_address`, ...). The registration sets them with
`Type.UseStrings` before `configure` runs. A host that calls `o.Type.UseStrings<HostStrings>()`
replaces them, and must copy the `identity.*` keys into its own resources.

## Change email

The `ChangeEmail` capability is on when `SendEmailChangeConfirmation` is set and either
`NotifyOldEmail` is set or `SkipOldEmailNotice` is `true` (an explicit opt-out).

1. The store refuses the current email, and an email in use (only when
   `IdentityOptions.User.RequireUniqueEmail` is on; the message does not say which user has it).
2. It makes a change email token. Nothing is saved.
3. `SendEmailChangeConfirmation` gets the user, the new email and the token. Send the link to
   the new address. The email changes only when the user opens the link and your app calls
   `UserManager.ChangeEmailAsync(user, newEmail, token)`.
4. `NotifyOldEmail` gets the old and the new email, without a token. Tell the old address that a
   change was requested.

## Password reset

The `ResetPassword` capability is on when `SendPasswordReset` is set. The store sends a reset
only to a confirmed address: `ConfirmedEmail` (the email when `EmailConfirmed`) or
`ConfirmedPhoneNumber` (the number when `PhoneNumberConfirmed`); each is null when not
confirmed. Send the message only to these. A user without a confirmed address gets
`identity.reset.no_address`, and the sender is not called. The store does not change the
password or the sessions: the user sets a new password on your reset page
(`UserManager.ResetPasswordAsync`, which also sets a new security stamp).

## Block and unblock

`Block` is on by default. The Identity user store must support lockout and security stamps;
otherwise the start fails (turn `Block` off in `o.Type.Capabilities`).

- A block sets `LockoutEnabled = true`, `LockoutEnd = DateTimeOffset.MaxValue` and a new
  security stamp, in one save. `SignInManager` then refuses the sign-in.
- An unblock sets `LockoutEnd = null`, `AccessFailedCount = 0` and a new security stamp.
  `LockoutEnabled` stays `true`.
- A user is blocked when lockout is on and the lockout ends in the year 9999 or later. A short
  lockout after failed sign-ins is not a block; it shows in the `lockout_end` field.
- `OnBlockChanged` runs after the save, for example to revoke refresh tokens. It must be
  idempotent. When it throws, the block stays saved, the run shows as failed, and the admin can
  block again ("already blocked").

### How sessions end

The new security stamp ends a cookie session at the next stamp check of your app:
`SecurityStampValidatorOptions.ValidationInterval` (Identity default: 30 minutes). AdminKit does
not change your options, and the block result shows a general text. We recommend an interval of
5 minutes or less:

```csharp
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(5));
```

Identity bearer tokens (`AddIdentityApiEndpoints`, `BearerTokenOptions.BearerTokenExpiration`)
live 1 hour by default and are not checked against the stamp. JWTs that your app issues are not
checked either. End them in `OnBlockChanged` or in your refresh flow.

## Counts for dashboard widgets

The store of each Identity user type also implements `IAdminUserStatsStore`. A widget reads it
with `store as IAdminUserStatsStore`. All counts run in the database and start from the filter of
the type.

| Part (`Supported`) | Needs | Members |
|---|---|---|
| `Created` | `o.CreatedAt` | `CountCreatedAsync`, `CountCreatedPerDayAsync`, `LatestCreatedAsync` |
| `LastSignIn` | `o.LastSignInAt` | `CountActiveAsync` |
| `Blocked` | nothing | `CountBlockedAsync` |
| `EmailConfirmation` | nothing | `CountUnconfirmedEmailAsync` |

- A part without its mapping is not in `Supported`, and its members throw
  `NotSupportedException`. The widget hides that tile. With no `LastSignInAt` mapping there are
  no activity tiles.
- A range is `[since, before)`: a user at `since` counts, a user at `before` does not. A user with
  no date is never counted.
- `CountCreatedPerDayAsync` takes 1 to 62 days. One query reads only the creation times in the
  window and C# puts each one in its day of the time zone (memory grows with the days, not with
  the users). No SQL time zone function is used.
- "Blocked" is the same as the user list filter: a timed lockout after failed sign-ins is not
  blocked. "Unconfirmed" is a user with an email that is not confirmed.
- Add an index on the mapped date columns (and on `LockoutEnd`) for a large user table. The
  numbers and the recommended indexes are in [performance-1x.md](performance-1x.md).
- **SQLite:** SQLite stores a `DateTimeOffset` as text and cannot compare or sort it. AdminKit maps
  its own tables itself. For your own user table, call `UseAdminKitSqliteDateTimes()` (package
  `AdminKit.Sqlite`) in `ConfigureConventions` of your context. It stores each `DateTimeOffset`
  property as an INTEGER of UTC microseconds, so the date columns that AdminKit reads (`CreatedAt`,
  `LastSignInAt` and Identity's `LockoutEnd`) and the `created_at` sort of the user list work.
  PostgreSQL and SQL Server need nothing: do not call it there.

  ```csharp
  protected override void ConfigureConventions(ModelConfigurationBuilder builder)
  {
      if (Database.IsSqlite())
      {
          builder.UseAdminKitSqliteDateTimes();
      }
  }
  ```

  - A new database needs nothing more. Add the call before you create the first migration.
  - A database that already has rows has TEXT date columns. The call changes the column type, so
    the next migration rebuilds each table that has such a column (EF Core does this for an
    `AlterColumn` on SQLite) and must convert the values first. Put this statement before the
    `AlterColumn` in the migration, once for each date column (here `Users.CreatedAt`). It is safe
    to run again, and it leaves `NULL` unchanged:

    ```sql
    UPDATE "Users" SET "CreatedAt" = CAST(unixepoch("CreatedAt") AS INTEGER) * 1000000
      + CASE WHEN instr("CreatedAt", '.') > 0
          THEN CAST(substr(substr("CreatedAt", instr("CreatedAt", '.') + 1,
                 length("CreatedAt") - instr("CreatedAt", '.') - 6) || '000000', 1, 6) AS INTEGER)
          ELSE 0 END
    WHERE "CreatedAt" LIKE '____-__-__ __:__:__%';
    ```

  - If you already map your own converter (for example `DateTimeOffsetToBinaryConverter`), you
    can keep it. Do not mix it with this call on the same column.
  - A value is stored in UTC and read back with a zero offset. The instant stays the same.

## Callbacks and tokens

- A token is only in `AdminIdentityEmailChangeContext.Token` and
  `AdminIdentityPasswordResetContext.Token`. Use it only in the link. Do not log or store it.
- `Services` in each context is the scope of the store call.
- When a callback throws, the store throws `AdminIdentityCallbackException` with
  `CallbackName` and `InnerExceptionType`. It has no inner exception, no text of your exception
  and no `Data`, because a mailer exception can hold the link with the token. AdminKit logs and
  audits it as a store failure. If you need the original exception, log it in your callback,
  without the token.
- A cancel of the call's own token goes out as `OperationCanceledException`.

## Limits

- `TUser` must derive from `IdentityUser<TKey>`. For another user model, write your own store.
- The list loads the full user rows (page size at most 100).
- The package uses `TypeConverter` and compiled expressions, so it is not trim-safe.
