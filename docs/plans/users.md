# Implementation plan: users module (#8)

- Issue: #8 (Users module: several app user types via `IAdminUserStore`)
- Status: approved (plan review round 2). Q1 to Q12 are decisions (section 16). Spikes S1 to S3
  done (section 14). PR 1 and PR 2 merged; PR 3 (actions) in review.
- Fixed decisions: ADR-0006 (module API), ADR-0007 (one `IAdminUserStore` per user type),
  ADR-0009 and ADR-0010 (public API), `docs/architecture.md` (sections "App users", "Module API",
  "Security model"), the modules plan ([modules.md](modules.md): `AdminKitBuilder.AddUserStore(key,
  ...)`, actions with the reason as the only input, change email as a dialog, bulk limit 100), the
  audit plan ([audit.md](audit.md): `WriteAroundAsync` with a result mapper, redaction rules) and
  the permissions plan ([permissions.md](permissions.md): evaluator, sensitive permissions, deny
  matrix).
- Builds on merged code: `AdminKitBuilder`, `AdminModuleSet`, `AdminBuiltInModules`,
  `AdminModuleCatalog`, `AdminModuleStrings`, `AdminPageScanner`, `AdminRouteView`, `AdminMenu`,
  `IAdminAuditLog` (both `WriteAroundAsync` overloads), `AdminAuditResult`. It uses #7 PR 2
  (`AdminUserRef`, `AdminUserTabs`, PR #45, in review) and #7 PR 3 (action runner, action bar, not
  started). Where this plan adds a detail that the documents do not give, it says so.

## 1. Scope

| In #8 (0.1) | Notes |
|---|---|
| `IAdminUserStore` contract and its optional capability interfaces in `AdminKit.Abstractions` | Section 3 |
| `AdminKitBuilder.AddUserStore<TStore>(key, configure)` | Section 4 |
| Permissions per user type: `users.<key>.read`, `.edit`, `.change_email`, `.reset_password`, `.block` | Section 5 |
| Pages: a user list per type (search, filters, sort, paging), a user detail page (profile, edit, tabs) | Section 6 |
| Change email dialog (new email + reason) and its checked service | Section 6 |
| Actions block, unblock, reset password (row; block and unblock also bulk) through the #7 runner | Section 7 |
| Audit of every host store write with `WriteAroundAsync` and a result mapper | Section 8 |
| Error handling for store exceptions, timeouts and "not found" | Section 9 |
| PII rules: what is shown, logged and audited | Section 10 |
| Start checks for user types, fields and capabilities; V17 gets "is a registered user type" | Section 4 |
| Module guide part "User stores" (`docs/modules.md`), `docs/architecture.md`, ADR-0007 amendment | Section 15 |

| Not in #8 | Why, and the owner |
|---|---|
| `AdminKit.Identity` (store over `UserManager<TUser>`) | #9. It implements this contract; the contract must not need Identity types |
| Subscriptions tab on the user detail page | #12. It uses `AddUserTab<T>` with the tab host that #8 places |
| User segments (saved rules over user attributes) | #15, later. The field descriptors of this plan are the base for segment attributes, but no segment API ships now |
| Create user, delete user, impersonate ("sign in as"), merge users | No 0.1 user. Impersonation is a security feature of its own. Delete is a GDPR erasure flow that the host owns |
| Cancel a pending email change, resend a confirmation | No 0.1 user. A later optional capability interface (no break, section 3) |
| Audit of reads (opening a user's details) | Q5 |
| A public fake store package for host tests | No 0.1 user. The fake store stays in `tests/` |
| Export of the user list | With admin endpoints (modules Q2) |

Order: PR 1 needs only merged code. PR 2 needs #7 PR 2 (#45). PR 3 needs #7 PR 3. The modules
plan says "#8 starts after #7 PR 3"; this plan starts PR 1 earlier (decision Q8).

## 2. Concepts

```text
AddAdminKit(...).AddUserStore<CustomerStore>("customer", t => { t.DisplayName = ...; t.Fields... })
   │  at the call: records user type "customer" in the built-in users module
   │    permissions users.customer.read/.edit/.change_email/.reset_password/.block
   │      (only those that the capabilities allow; read always)
   │    menu group "users" (first call) + menu link "/users/customer"
   │    actions users.customer.block/.unblock/.reset_password (by capability)
   │  services: keyed scoped IAdminUserStore "customer" → CustomerStore
   ▼
AdminUserTypeCatalog (frozen with the module catalog)
   ▼
pages /users/{type}, /users/{type}/details?id=  ──►  AdminUserService (internal, scoped)
actions (runner, #7 PR 3)               ──►      │ permission check (database path for writes)
change email dialog, profile edit form  ──►      │ child DI scope + timeout per store call
                                                  │ IAdminAuditLog.WriteAroundAsync (writes)
                                                  ▼
                                           host IAdminUserStore (keyed by type)
```

- A user type is data (key, display name, fields, capabilities) that AdminKit checks on start, plus
  one store service. The store owns the users, their rules and their side effects.
- AdminKit keeps no app user data. It keeps only the user type key and the user ID in audit
  entries (ADR-0007).
- One service (`AdminUserService`) is the only path from the UI to a store. Every method checks
  the permission first (modules guide rule 8), so a Blazor event handler cannot skip a check.

## 3. Public API: the store contract (`AdminKit.Abstractions`)

All types are in namespace `AdminKit`. Every public member gets XML docs and a
`PublicAPI.Unshipped.txt` line. Data types are `sealed class` with `init` properties (not
positional records), so a later version can add an optional property without a break (same rule
as `AdminActionDefinition<T>`).

### Capability interfaces (a change from the architecture sketch)

The sketch has one interface with six methods and a `Capabilities` flag. This plan splits the
write methods into optional interfaces. The capabilities come from the interfaces that the store
type implements (Q2):

- A store implements only what it supports. It does not write methods that throw
  `NotSupportedException`, and a flag cannot say "supported" for a method that does not work.
- A new capability later (for example cancel a pending email change) is a new interface. No
  store breaks. A new member on one large interface breaks every store.
- `AddUserStore<TStore>` reads the interfaces from `typeof(TStore)`, so no DI and no instance is
  needed at registration (the modules plan rule).

```csharp
namespace AdminKit;

/// Reads the app users of one user type. Required. The host implements it and registers it with
/// AdminKitBuilder.AddUserStore. A store returns no passwords, password hashes, tokens or other
/// secrets.
/// Type scope (every member of this interface and of the capability interfaces): the store
/// sees and changes only users of its own user type. An ID of a user of another type, or of no
/// user, is "not found": FindAsync returns null, a write returns AdminUserResult.NotFound() and
/// changes nothing, SearchAsync never returns it. A store class that serves several keys reads
/// its key with [ServiceKey] and filters by it.
/// Cancellation: every member honors its CancellationToken (section 9).
public interface IAdminUserStore
{
    /// One page of users of this type that match the query. The store applies search, filters
    /// and sort.
    Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken);

    /// The user, or null when no user of this type has this ID.
    Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken);
}

/// Capability EditProfile: changes the editable profile fields.
public interface IAdminUserProfileStore : IAdminUserStore
{
    Task<AdminUserResult> UpdateProfileAsync(AdminUserProfileChange change,
        CancellationToken cancellationToken);
}

/// Capability ChangeEmail: starts an email change. The store sends a confirmation to the new
/// address; the change applies only after the user confirms it. The store should also tell the
/// old address that a change was requested (AdminUserTypeOptions.NotifiesOldEmail says if it
/// does).
public interface IAdminUserEmailStore : IAdminUserStore
{
    Task<AdminUserResult> RequestEmailChangeAsync(AdminUserEmailChange change,
        CancellationToken cancellationToken);
}

/// Capability ResetPassword: the store creates the reset token and sends the message. The token
/// never returns to AdminKit.
public interface IAdminUserPasswordStore : IAdminUserStore
{
    Task<AdminUserResult> SendPasswordResetAsync(AdminUserPasswordReset request,
        CancellationToken cancellationToken);
}

/// Capability Block: blocks and unblocks sign-in. What a block also does (revoke sessions and
/// tokens, stop jobs) is the store's business.
public interface IAdminUserBlockStore : IAdminUserStore
{
    Task<AdminUserResult> SetBlockedAsync(AdminUserBlockChange change,
        CancellationToken cancellationToken);
}

[Flags]
public enum AdminUserCapabilities
{
    None = 0,
    EditProfile = 1,
    ChangeEmail = 2,
    ResetPassword = 4,
    Block = 8,
}
```

The write methods take a request object, not loose parameters, so a later field (for example a
"notify the user" flag) is not a break.

### Query and list

```csharp
public sealed class AdminUserQuery
{
    /// Free text from the search box: trimmed, 1 to 200 characters, or null. The store decides
    /// what it matches (name, email, ID).
    public string? Search { get; init; }

    /// Filter values by field key. Only fields with Filterable = true. The value type follows the
    /// field kind: Text and Choice → string, Boolean → bool.
    public IReadOnlyDictionary<string, object> Filters { get; init; } = ...empty;

    /// Blocked filter: null = all users, true = blocked only, false = not blocked only.
    public bool? Blocked { get; init; }

    /// Sort field key (Sortable = true, or a built-in key: "display_name", "email",
    /// "created_at"), or null for the store's default order.
    public string? SortBy { get; init; }
    public bool SortDescending { get; init; }

    /// Zero-based page index and page size (1 to 100).
    public int PageIndex { get; init; }
    public int PageSize { get; init; } = 25;
}

public sealed class AdminUserList
{
    public required IReadOnlyList<AdminUserSummary> Items { get; init; }

    /// The total count of matching users, or null when the store cannot count cheaply. With null,
    /// the list shows "next page" by HasMore instead of page numbers.
    public long? TotalCount { get; init; }

    /// True when a page after this one has users. Used when TotalCount is null.
    public bool HasMore { get; init; }
}

public sealed class AdminUserSummary
{
    public required string Id { get; init; }          // 1 to 200 characters
    public required string DisplayName { get; init; }
    public string? Email { get; init; }
    public bool IsBlocked { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }

    /// Values of the fields with ShowInList = true, by field key.
    public IReadOnlyDictionary<string, object?> Values { get; init; } = ...empty;
}

public sealed class AdminUserDetails
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string? Email { get; init; }
    public bool? EmailConfirmed { get; init; }

    /// The new email of a change that waits for confirmation, or null.
    public string? PendingEmail { get; init; }
    public bool IsBlocked { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? LastSignInAt { get; init; }

    /// Values of all declared fields, by field key. A missing key shows as empty.
    public IReadOnlyDictionary<string, object?> Values { get; init; } = ...empty;

    /// An optional concurrency token (for example a row version). AdminKit returns it in
    /// AdminUserProfileChange.Version; the store can refuse a stale change with Conflict.
    public string? Version { get; init; }
}
```

Paging is offset based (page index and size) with an optional total (Q6). Stores over an
external identity provider that pages with a cursor can keep the cursor in their own cache or
read forward; this is a known cost (risk R6).

### Field descriptors

The fields are declared at registration (section 4), so the list columns, the filters, the edit
form and the start checks need no store call.

```csharp
public enum AdminUserFieldKind
{
    Text = 0, MultilineText = 1, Phone = 2, Url = 3,
    Boolean = 4, WholeNumber = 5, DecimalNumber = 6, Date = 7, DateTime = 8, Choice = 9,
}

public sealed class AdminUserField
{
    /// ^[a-z][a-z0-9_]*$, at most 50 characters, unique in the user type. Reserved: id,
    /// display_name, email, blocked, created_at, last_sign_in_at.
    public required string Key { get; init; }

    /// Strings key or text of the label.
    public required string Label { get; init; }
    public required AdminUserFieldKind Kind { get; init; }

    public bool Editable { get; init; }
    public bool Required { get; init; }
    public bool ShowInList { get; init; }
    public bool Filterable { get; init; }               // Text, Boolean, Choice only
    public bool Sortable { get; init; }

    /// Text kinds: maximum length (1 to 4,000; default 200). Pattern: a .NET regular expression,
    /// checked with a 100 ms timeout; it must compile on start.
    public int? MaxLength { get; init; }
    public string? Pattern { get; init; }

    /// WholeNumber, DecimalNumber, Date, DateTime: inclusive limits, of the value type of the kind.
    public object? Min { get; init; }
    public object? Max { get; init; }

    /// Choice: the allowed values with their labels (at least one, values unique).
    public IReadOnlyList<AdminUserChoice> Choices { get; init; } = [];

    /// True: the audit stores the old and new value of this field. False (default): the audit
    /// stores only that the field changed. See section 10.
    public bool AuditValues { get; init; }
}

public sealed record AdminUserChoice(string Value, string Label);
```

Value types by kind: `string` (Text, MultilineText, Phone, Url, Choice), `bool`, `long`,
`decimal`, `DateOnly`, `DateTimeOffset`. A `Url` value renders as a link only when it is an
absolute URI with scheme `http`, `https` or `mailto`; any other value (for example `javascript:`
or `data:`) renders as plain text. The edit form refuses such a value for a `Url` field. A store value of another type shows as text, and a
warning is logged once per field and type (not the value).

### Write requests and the result

```csharp
public sealed class AdminUserProfileChange
{
    public required string UserId { get; init; }

    /// Only the changed editable fields, by key, with values that passed the descriptor checks.
    public required IReadOnlyDictionary<string, object?> Changes { get; init; }

    /// AdminUserDetails.Version from the details that the form showed, or null.
    public string? Version { get; init; }
    public string? Reason { get; init; }
}

public sealed class AdminUserEmailChange
{
    public required string UserId { get; init; }
    public required string NewEmail { get; init; }      // trimmed, syntax checked, ≤ 254
    public required string Reason { get; init; }
}

public sealed class AdminUserPasswordReset
{
    public required string UserId { get; init; }
    public required string Reason { get; init; }
}

public sealed class AdminUserBlockChange
{
    public required string UserId { get; init; }
    public required bool Blocked { get; init; }
    public required string Reason { get; init; }
}

public enum AdminUserError
{
    None = 0,
    NotFound = 1,        // no user of this type with this ID
    Invalid = 2,         // the store refused a value; FieldErrors can name fields
    Conflict = 3,        // for example the email is in use, a stale Version, already blocked
    Rejected = 4,        // a business rule refused the change; Message says why
}

public sealed class AdminUserResult
{
    public bool Succeeded { get; }
    public AdminUserError Error { get; }

    /// Strings key or text shown to the admin, or null for the default text of the error. It is
    /// not audited (it can hold personal data, section 10).
    public string? Message { get; }

    /// Messages by field key for Invalid.
    public IReadOnlyDictionary<string, string> FieldErrors { get; }

    public static AdminUserResult Success();
    public static AdminUserResult NotFound();
    public static AdminUserResult Invalid(IReadOnlyDictionary<string, string> fieldErrors,
        string? message = null);
    public static AdminUserResult Conflict(string? message = null);
    public static AdminUserResult Rejected(string message);
}
```

The contract has no member that can carry a password, a hash or a token back to AdminKit.

**Type scope is a contract rule, and AdminKit checks it too.** AdminKit cannot see the type of a
user ID, so the store must keep the rule above (otherwise `/users/customer/details?id=<partner id>` with
`users.customer.*` reads or blocks a partner). AdminKit adds what it can:

- The detail page renders the header, the profile, the action bar and the tabs only after
  `FindAsync` of that type's store returned the user. On null it shows "not found", and no tab
  (for example the #12 subscriptions tab) gets the `AdminUserRef`.
- Every write first calls `FindAsync` of the same store in the same child scope; on null the
  write returns `NotFound` (audited as `failed` / `not_found`) and the write method is not
  called. This is a second guard, not a replacement for the store rule (a race between the two
  calls is the store's rule to stop).
- The module guide states the rule in "User stores". #9 (`AdminKit.Identity`) takes a required
  per-type predicate (for example `Expression<Func<TUser, bool>>`) when one `UserManager<TUser>`
  serves several keys, and applies it in every method; #9 inherits this rule as an acceptance
  criterion. A
store that needs the acting admin injects `IAdminContext` (section 4, child scope).

## 4. Registration (`AdminKit`)

```csharp
namespace AdminKit;

public sealed class AdminKitBuilder
{
    // existing: Services, AddModule<T>(), AddModule(instance)

    /// Registers an app user type and its store. Records at once, in the built-in users module:
    /// the permissions users.<key>.*, the menu entry of the type in group "users", and the
    /// actions that the capabilities allow. Registers TStore as a keyed scoped IAdminUserStore
    /// with the key. The rules are checked when the host starts.
    public AdminKitBuilder AddUserStore<TStore>(string key, Action<AdminUserTypeOptions> configure)
        where TStore : class, IAdminUserStore;
}

public sealed class AdminUserTypeOptions
{
    /// Strings key or text: the plural name in the menu and the list title ("Customers").
    public string DisplayName { get; set; } = "";

    /// Resources for DisplayName, field labels, choice labels and store messages.
    public AdminUserTypeOptions UseStrings<TResources>();

    /// The capabilities to use. Default: every capability that TStore implements. A flag that
    /// TStore does not implement fails the start. Use it to turn a capability off (for example
    /// a ready store whose email change the host does not want in the admin).
    public AdminUserCapabilities? Capabilities { get; set; }

    public IList<AdminUserField> Fields { get; }

    /// Menu icon (SVG markup or path data) and order inside group "users".
    public string? Icon { get; set; }
    public int Order { get; set; }

    /// Timeout of one store call: 1 second to 5 minutes. Default 30 seconds. The store must
    /// honor the CancellationToken (section 9).
    public TimeSpan StoreTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// True when the store tells the old address about a requested email change (ChangeEmail).
    /// Default false. The store does the sending; AdminKit only shows and audits this value.
    public bool NotifiesOldEmail { get; set; }
}
```

Host code:

```csharp
builder.Services.AddAdminKit(o => o.UseNpgsql(cs))
    .AddUserStore<CustomerStore>("customer", t =>
    {
        t.DisplayName = "Customers";
        t.Fields.Add(new AdminUserField { Key = "country", Label = "Country",
            Kind = AdminUserFieldKind.Choice, Editable = true, ShowInList = true,
            Filterable = true, AuditValues = true, Choices = [...] });
    })
    .AddUserStore<PartnerStore>("partner", t => t.DisplayName = "Partners");
```

How it works:

- `configure` runs at once (not in the lazy options pipeline), so the call can record the
  definitions before the catalog freezes. A call after the container is built throws, as
  `AddModule` does.
- The built-in `users` module is configured inside `AddAdminKit` with no user type. The internal
  `AdminModuleSet` gets a method that adds definitions to a built-in module after its `Configure`
  returned (only `AddUserStore` uses it). With no user type, the module has no permission, no
  menu group and no page in the menu; its pages answer "not found" for every type.
- The store is registered with `Services.AddKeyedScoped<IAdminUserStore, TStore>(key)`. One store
  class can serve two keys; it reads its key with `[ServiceKey]` and must filter by it (type
  scope, section 3). AdminKit never resolves `TStore` unkeyed.
- Capabilities = the interfaces of `TStore`, masked by `Capabilities` when it is set.

Start checks (one `OptionsValidationException` with the other module checks; numbers continue the
modules plan list):

| # | Check |
|---|---|
| V20 | Key matches `^[a-z][a-z0-9_]*$`, 1 to 40 characters (the longest permission, `users.<key>.reset_password`, stays under 100), unique |
| V21 | Key is not a built-in audit target type: `admin`, `role`, `token`, `invitation`, `audit` (the key is the audit `target_type`, audit plan section 2) |
| V22 | `DisplayName` not empty |
| V23 | `Capabilities` has a flag that `TStore` does not implement |
| V24 | Field: key rule, reserved key, duplicate key, empty label |
| V25 | Field: `Filterable` on a kind other than Text, Boolean, Choice; `Choice` without choices or with duplicate values; `MaxLength` out of range; `Pattern` does not compile; `Min`/`Max` of the wrong type or `Min > Max` |
| V26 | `StoreTimeout` out of range |
| V17 (extended) | The `userType` of a tab or an action is a registered user type |

## 5. Permissions

Per user type, registered by `AddUserStore` in module `users`:

| Permission | Registered when | Grant to | Sensitive (MFA) | Allows |
|---|---|---|---|---|
| `users.<key>.read` | always | Admin, Manager | no | list, detail, tabs (with the tab permission) |
| `users.<key>.edit` | EditProfile | Admin | no | profile edit form |
| `users.<key>.change_email` | ChangeEmail | Admin | yes | change email dialog |
| `users.<key>.reset_password` | ResetPassword | Admin | yes | reset password action |
| `users.<key>.block` | Block | Admin | yes | block and unblock actions |

- Names are the ones fixed in ADR-0007, the modules plan and the architecture (Q1).
- Only supported capabilities get a permission, so the roles page shows no permission that does
  nothing. A capability that is turned off later removes its permission; it stays in custom roles
  and grants nothing (module guide, "Versions").
- `change_email` and `reset_password` are sensitive because together they are an account takeover
  path. `block` is sensitive because it stops a user's access (Q3).
- Descriptions: resource keys with the type name as an argument ("Read {0}"), in
  `AdminKitStrings`.
- Every write needs `.read` too: the detail page that holds the controls needs it.

## 6. Pages

All pages are in the `AdminKit` assembly (built-in module, always scanned).

### Per-type page permission (a change from the static page attribute)

A page has exactly one static `[AdminPermission("...")]`. The users pages serve every type from one
route, so the permission depends on the route value `type`. This plan adds an internal attribute
`AdminUserTypePermissionAttribute(string verb)` (internal type, so only AdminKit pages can use it)
and a new access rule. The rule fails closed:

- The scanner records it as a new `AdminPageAccess.UserType` (with the verb), not as `AnyAdmin`.
- At the endpoint (prerender and the HTTP request) it requires the admin scheme and a signed-in
  admin, as `[AdminAnyAdmin]` does. The type check happens in the route view (below), before any
  page content renders, also in prerender.
- `AdminPermissionEvaluator.CheckPageAsync(Type)` without route values **denies** a `UserType`
  page (`MissingPermission`). A new overload `CheckPageAsync(Type, IReadOnlyDictionary<string,
  object?> routeValues)` does the check:
  1. Read `type` from the route values. Missing, not a string, or no exact ordinal match of a
     catalog key: not found. The overload returns an internal page-check result (allowed,
     forbidden with an `AdminForbiddenReason`, or not found); the route view shows the not-found
     page. The public `AdminForbiddenReason` gets no new value.
  2. Build the permission from the **catalog key** (not from the route text):
     `users.<catalog key>.<verb>`, and check it with the evaluator as any page permission
     (sensitive → MFA).
- Every caller passes the route values or gets a deny: `AdminRouteView` passes
  `RouteData.RouteValues`; the recheck after a role change passes `shown.RouteValues`;
  `AdminNavMenu` does not check these pages (the per-type menu links carry their own permission,
  below). A unit test fails when a caller of `CheckPageAsync(Type)` meets a `UserType` page and
  allows it.
- The deny matrix (`AdminDenyMatrix`) expands each such page once per registered type: no roles,
  a permission of another type, holder, an unknown type, a type in other case (`Customer`).
- The services check again on every call (section 2), so a page check is not the only guard.

### Menu

Group `users` ("Users", order after the core groups), registered on the first `AddUserStore`. One
entry per type, link `users/<key>`, permission `users.<key>.read`. `AddMenuItem<TPage>` needs a
route without parameters, so the module catalog gets an internal menu link (href + permission) that
only built-in modules use; `AdminMenu` filters it by the permission.

### User list `/users/{type}`

- Title: the type's `DisplayName`. Server-side `MudTable`: columns display name, email, status
  (blocked chip), created, then the `ShowInList` fields in declaration order.
- Search box (debounce 300 ms, 1 to 200 characters), a filter per `Filterable` field (text box,
  yes/no/any, choice list) and a status filter.
- **URL state.** The query string holds only the status filter, Boolean and Choice filters, the
  sort and the page. The search text and the Text filters stay in component state, because they
  hold names and emails, and a reload or a shared link is an HTTP GET (prerender) that request
  logs and proxies record. A reload clears them.
- Sort by clicking a sortable column. Page sizes 25, 50, 100. With `TotalCount` null: previous and
  next buttons by `HasMore`.
- Row click opens the detail page. Row selection and the action bar (bulk block and unblock) come
  in PR 3.
- States: loading, empty ("No users match"), error (section 9) with a retry button.

### User detail `/users/{type}/details?id=...`

- Route `/users/{type}/details?id=...` (spike S2, Q7): the ID is percent-encoded in the query
  string (`Uri.EscapeDataString`) and decoded once by `[SupplyParameterFromQuery]`. IDs with `/`,
  `+`, `|`, `@`, `%2F` are tested.
- Header: display name, email (with "pending: <email>" when `PendingEmail` is set), status chip,
  created and last sign-in, the action bar (row actions, PR 3), the "Change email" button
  (with `change_email` and the capability).
- Profile card: every declared field with its value. With `edit` and the capability: an "Edit"
  button opens a form of the editable fields, with the descriptor checks on the client and on the
  server (the service checks again), an optional reason, and the `Version` from the loaded
  details. Only changed fields are sent. Field errors from the store show on their fields.
- Tabs: the `AdminUserTabs` host of #7 PR 2 with `AdminUserRef(type, id)`, below the profile card.
  The profile is not a tab (no slot change needed).
- "Not found" when `FindAsync` returns null: a not-found view with a link back to the list.

### Change email dialog

Fields: new email (trimmed, at most 254 characters, `System.Net.Mail.MailAddress` parse plus the
rule "has one `@` and a dot in the domain", different from the current email, case-insensitive)
and reason (1 to 1,000 characters, required). Text: "The user gets a confirmation message at the
new address. The email changes after the user confirms it." When `NotifiesOldEmail` is false, the
dialog adds: "The current address is not told about this change." It calls
`AdminUserService.RequestEmailChangeAsync`, which does the same steps as the runner: a short unit
with `EnsurePermissionAsync("users.<type>.change_email")` (database path), then
`WriteAroundAsync` with a result mapper around the store call. `MfaRequired` goes to the step-up
page (permissions R8).

## 7. Actions (#7 PR 3 runner)

`AddUserStore` registers, per type and capability:

| Action ID (= audit action) | Permission | Scope | Confirmation | Reason |
|---|---|---|---|---|
| `users.<key>.block` | `users.<key>.block` | Row and bulk | yes | required |
| `users.<key>.unblock` | `users.<key>.block` | Row and bulk | yes | required |
| `users.<key>.reset_password` | `users.<key>.reset_password` | Row only (Q11) | yes | required |

- `UserType = key` on each definition, so the action bar shows them only for that type.
- `RunAsync` calls `AdminUserService` (internal), which resolves the keyed store in a child scope
  with the timeout (section 9) and maps the result: `Succeeded` → `AdminActionResult.Success(
  before: new { blocked = !change.Blocked }, after: new { blocked = change.Blocked })`; a failure →
  `AdminActionResult.Failure(<message key of the error>)`. The runner maps it to the audit result.
- The runner does the permission check per target, the reason rules, the bulk limit (more than
  100 refused before any run) and the summary. #8 adds nothing to these rules.
- Block and unblock both show (modules plan). "Already blocked" is the store's `Conflict`, audited
  as `failed` with reason `conflict`.

## 8. Audit

Every store write goes through `IAdminAuditLog.WriteAroundAsync` with the result mapper. Reads
(`SearchAsync`, `FindAsync`) are not audited (Q5).

| Write | Action | Target | Before / after | Reason (attempted) | Result |
|---|---|---|---|---|---|
| Profile edit | `users.<key>.edit` | `<key>`, user ID | `{ "changed": [keys] }` plus, for fields with `AuditValues`, `{ "values": { key: old } }` / `{ key: new }` | admin reason or null | mapper |
| Change email | `users.<key>.change_email` | `<key>`, user ID | none / `{ "pendingConfirmation": true, "oldAddressNotified": <NotifiesOldEmail> }` | admin reason | mapper |
| Reset password | `users.<key>.reset_password` | `<key>`, user ID | none | admin reason | via runner |
| Block / unblock | `users.<key>.block` / `.unblock` | `<key>`, user ID | `{ "blocked": bool }` | admin reason | via runner |

- Mapper (internal, one place): `Succeeded` → `AdminAuditResult.Succeeded(after)`; else
  `AdminAuditResult.Failed(reason: <error code>)` with the code `not_found`, `invalid` (plus the
  field keys, not the messages), `conflict` or `rejected`. The store `Message` is never audited.
- Exceptions and cancel: `WriteAroundAsync` writes `failed` with the exception type name and
  throws again (merged behavior). A timeout is a cancel, so a timed-out write is `failed` in the
  audit although the store can have finished (R3); the UI says so.
- `before` for a profile edit comes from the details that the form loaded (no extra read).
- The redactor still applies (name rules, `[AdminAuditRedact]`), but these shapes hold no secret
  by design.

## 9. Errors, timeouts, scopes

- **Child scope per store call.** In a Blazor circuit a scoped service lives as long as the tab. A
  store over a host `DbContext` (and #9 over `UserManager<TUser>`) must not live that long. So
  `AdminUserService` creates an async child scope per store call and resolves the keyed store in
  it. It copies the admin principal, the remote IP and the correlation ID into the child scope's
  `AdminAuthenticationState` and `AdminContext`, so a store that injects `IAdminContext` sees the
  acting admin, and its own audit entries get the IP (spike S1). The unit of work is a singleton
  over an `AsyncLocal`, so the `WriteAroundAsync` "no active unit" guard is the same in the child
  scope.
- **Timeout.** Each call gets a token linked to the caller's token and `StoreTimeout`. The store
  must honor it (contract rule, module guide). AdminKit does not depend on that: it awaits the
  call with `Task.WaitAsync(token)`, so a store that ignores the token still gives a timeout to
  the admin on time. The child scope of a call that did not stop is disposed only when the call
  task ends (a continuation), with a warning "store call did not honor cancellation" (user type
  and operation). Read
  timeout: the page shows "The user store did not answer in time" with retry. Write timeout: "The
  store did not answer in time. The change may have happened; reload the user to check." The
  audit has `failed` with `OperationCanceledException` (R3).
- **Store exception.** Logged at Error with the user type, the operation and the user ID (event
  IDs in the users range), with the exception (the host's own log). The admin sees a general
  error text; the circuit stays. For a write, the audit has `failed` with the exception type.
  `AdminForbiddenException` is not a store error: it goes to the access or step-up handling.
- **Not found.** `FindAsync` null → not-found view. A write that returns `NotFound` → message
  "The user no longer exists" and `failed` / `not_found` in the audit.
- **Bad store data.** A summary or details with an empty `Id` or `DisplayName` is skipped with a
  warning (list) or treated as not found (detail). More than `PageSize` items: the extra items
  are dropped with a warning.
- **Invalid input** (descriptor checks, email syntax, reason length) is refused before any
  permission check or store call; nothing is audited, as in the runner.

## 10. PII

| Where | What | Rule |
|---|---|---|
| Pages | Name, email, pending email, field values | Shown only with `users.<type>.read`. No masking in 0.1 |
| Audit | User type key, user ID, changed field keys, admin reason | Field values only for `AuditValues = true` fields; no email addresses; no store messages |
| Logs | User type, operation, user ID, exception | Never search text, filter values, field values or emails. The store exception is logged as it is (host data in the host's log) |
| URL | Type key, user ID, status, Boolean and Choice filter values, sort, page | Search text and Text filter values never go in the URL (they stay in component state): a GET of the page is in request logs and proxies. A user ID in the path is pseudonymous |
| Reason text | Free text from the admin | The guide tells admins and hosts: a ticket reference, not personal data. Not scanned (audit plan rule 5) |

Why no values by default: the audit table is append-only and keeps entries for at least 90 days
(retention plan), so an erasure request cannot remove a value from it. Field keys and user IDs are
pseudonymous; the host maps them. A host that needs the values for a non-personal field (plan,
country, role) sets `AuditValues = true` (Q4).

## 11. Security

- Every service method checks its permission first. Writes check on the database path in a short
  unit before `WriteAroundAsync` (which refuses to run inside a unit). Reads use the cached check.
- Type isolation: a permission of type A never opens type B; the deny matrix proves it.
- The keyed store is resolved only from the route `type` that is in the catalog. An unknown type
  never reaches DI.
- No secret path: the contract cannot return a token or password (section 3), and the UI has no
  field for one.
- Sensitive writes need an MFA session (section 5).
- Bulk: only block and unblock; at most 100 targets; each target has its own check and audit
  entries (runner).
- Field `Pattern` runs with a timeout (ReDoS); patterns come from host code, not from data.

## 12. Tests

A fake store in `tests/AdminKit.TestModule` (`FakeUserStore`): in memory, implements every
capability interface, with switches for "throw", "delay" (for timeouts), "not found", "invalid",
"conflict", and a counter of calls and scopes. `ReadOnlyUserStore` implements only
`IAdminUserStore`. The test host registers both (`customer` with all capabilities, `partner`
read-only) in a new `Scenario`.

### Unit (`tests/AdminKit.Tests`)

- Registration: capabilities from interfaces; the `Capabilities` mask; permissions, menu link and
  actions per capability; keyed store registration; a call after the freeze throws.
- Start checks V17 (extended) and V20 to V26: one test per row, and several problems in one
  exception.
- Field value checks per kind (required, length, pattern with timeout, range, choice).
- Query building: search trim and length, filter value types, page size limits, sort keys.
- Result mapping to the audit result and to the action result; audit shapes hold no email and
  no value of a field without `AuditValues`.
- Child scope: the store gets a new scope per call and sees the acting admin in `IAdminContext`.
- Timeout: a delayed store cancels at `StoreTimeout`; a non-cooperative store (ignores the
  token) still surfaces the timeout on time, its scope is disposed after it ends, and the warning
  is logged.
- Child scope: `IAdminContext` in the store has the actor, the remote IP and the correlation ID.
- Type scope: one `FakeUserStore` class under two keys (`customer`, `partner`) filters by its
  `[ServiceKey]`; the customer store returns null and `NotFound` for a partner ID; a write on a
  partner ID through the customer type never calls the write method.
- Per-type page rule: `CheckPageAsync(Type)` denies a `UserType` page; the overload gives not found
  for a missing, unknown or other-case type and builds the permission from the catalog key.
- `Url` field: `https`, `http`, `mailto` render as links; `javascript:`, `data:`, relative values
  render as text and are refused by the edit form.

### Components (bUnit)

- List: columns from descriptors, search debounce, filters and sort in the query string, paging
  with and without `TotalCount`, empty, error and retry.
- Detail: values per kind, pending email, not found, edit button only with `edit` and the
  capability, form checks, store field errors on their fields, only changed fields sent.
- Change email dialog: checks, required reason, `MfaRequired` → step-up.
- Action bar on list and detail (PR 3): only the actions of the type's capabilities.

### Integration (`tests/AdminKit.IntegrationTests`, Testcontainers PostgreSQL)

- Deny matrix over the per-type pages: no roles, other type's permission, holder, unknown type;
  sensitive writes without MFA. Cross-type row: a holder of all `users.customer.*` opens
  `/users/customer/details?id=<partner id>` and gets not found, no tab renders, and a block of that ID
  returns not found with no change to the partner.
- Prerender of `/users/customer` without the permission renders no user data. A search does not
  change the URL.
- Audit: a profile edit, an email change and a block each write `attempted` then `succeeded` or
  `failed` linked by `attempt_id`, with the shapes of section 8; a throwing store writes `failed`
  with the type name; a timeout writes `failed`.
- Bulk block of 101 users is refused; 3 users with one failure gives 2 succeeded and 1 failed.
- Unknown type and unknown user give the not-found page.
- Menu: a manager with `users.customer.read` sees only "Customers".

## 13. Public API

`AdminKit.Abstractions`: `IAdminUserStore`, `IAdminUserProfileStore`, `IAdminUserEmailStore`,
`IAdminUserPasswordStore`, `IAdminUserBlockStore`, `AdminUserCapabilities`, `AdminUserQuery`,
`AdminUserList`, `AdminUserSummary`, `AdminUserDetails`, `AdminUserField`, `AdminUserFieldKind`,
`AdminUserChoice`, `AdminUserProfileChange`, `AdminUserEmailChange`, `AdminUserPasswordReset`,
`AdminUserBlockChange`, `AdminUserError`, `AdminUserResult`.

`AdminKit`: `AdminKitBuilder.AddUserStore<TStore>`, `AdminUserTypeOptions`.

Internal: `AdminUserService`, `AdminUserTypeCatalog`, the per-type page attribute, the menu link,
the pages and dialogs, the result mappers. #9 needs only the public types above (it adds an
extension method on `AdminKitBuilder`, for example `AddIdentityUserStore<TUser>(key, ...)`).

`AdminUserList` is not named `AdminPage<T>` (the architecture sketch): "page" already means an
admin page in this code base.

## 14. Spike (before PR 1, results in this file)

- S1: a child scope with the copied authentication state gives the store the acting admin in
  `IAdminContext`; `IAdminAuthorization` in that scope is not used by the store path.
- S2: user IDs with `/`, `+`, `|`, `@`, spaces round-trip through `/users/{type}/{id}` in the Blazor
  router and in the prerender request.
- S3: `AdminRouteView` can read route values for the per-type check before the page renders, in
  prerender and interactive mode.

Results (2026-12-04, .NET 10, Chromium through Playwright against Kestrel):

- **S1 passes.** A scope from `IServiceScopeFactory` with `AdminContext.CopyFrom(circuitContext)`
  (new internal method: principal, remote IP, correlation ID) gives a keyed scoped store an
  `IAdminContext` with the acting admin, the IP and the correlation ID of the circuit. The
  `AdminUnitOfWork` in the child scope is the same singleton.
- **S2: the path form fails one case; Q7 takes the query string.** A temporary page
  `/module/item/{id}` and a page `/module/item?id=` (`[SupplyParameterFromQuery]`) were loaded with
  `Uri.EscapeDataString(id)` as a prerender GET, as a full browser load (prerender, then the
  circuit) and as an in-circuit navigation. In the path form, `a/b`, `a+b`, `a|b`,
  `user@example.com`, `a b`, `ü-ß`, `a?b#c&d=e`, `%`, `100%`, `x%41y`, `x%25y` and leading or
  trailing spaces round-trip in all three modes. An ID that contains the text `%2F` or `%2f`
  (for example `x%2Fy`) arrives as `x/y` in all three modes: the server keeps `%2F` encoded in the
  path, and the router decodes it a second time. That is a different user ID, not an error. The
  query form round-trips every case above, `x%2Fy` included. So the detail page is
  `/users/{type}/details?id=<Uri.EscapeDataString(id)>` (section 6, Q7), and the list links to it.
- **S3 passes.** The route values (`type`) reach the route view and the page in prerender, in the
  first interactive render and after an in-circuit navigation (shown by the S2 pages, whose
  parameters come from `RouteData.RouteValues`).

## 15. Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | The per-type page rule is a second access path next to the static attribute | Internal attribute, AdminKit pages only; fails closed without route values; catalog key; same evaluator; deny matrix per type; services check again |
| R2 | A scoped store lives for the circuit and holds a stale `DbContext` | Child scope per store call (section 9) |
| R3 | A timed-out write can have happened in the store, but the audit says `failed` | UI text says "may have happened"; reason holds the exception type; a repeated block returns Conflict |
| R4 | PII in the audit or logs | No values by default, no emails, no store messages, no search text in logs (section 10); unit tests on the shapes |
| R5 | Five permissions per type make the roles page long | Only supported capabilities register; roles UI groups by module |
| R6 | Offset paging is slow or not possible for some external providers | `TotalCount` optional, `HasMore`; a cursor can come as an optional query property later (Q6) |
| R7 | `AdminModuleSet` gets a path that adds to a built-in module after `Configure` | Internal, used only by `AddUserStore`; same freeze and validation |
| R8 | #45 or #7 PR 3 change their API in review | PR 2 and PR 3 start after those merge; PR 1 does not use them |
| R9 | A store breaks the type scope rule (cross-type IDOR) | Contract rule on every member; `FindAsync` guard before writes and tabs; #9 required per-type predicate; guide; two-key test and deny-matrix row |
| R10 | A store ignores cancellation | `WaitAsync` surfaces the timeout; late scope disposal; warning log; test |

## 16. Decisions (maintainer answers in the plan review)

| # | Question | Decision |
|---|---|---|
| Q1 | Permission names: the task text has `.email` and `.password_reset`; ADR-0007, the modules plan and the architecture fix `.change_email` and `.reset_password` | Keep `.change_email` and `.reset_password` (already in ADR-0007, the docs and permission tests; a rename later is a break) |
| Q2 | One interface with a `Capabilities` flag (sketch), or optional capability interfaces | Capability interfaces (section 3): no throwing stubs, new capabilities without a break; `Capabilities` stays as a mask on the registration |
| Q3 | Which permissions are sensitive | `change_email`, `reset_password`, `block`; not `read`, not `edit` |
| Q4 | Profile edit audit: values or field keys only | Field keys only; values only for fields with `AuditValues = true`; never email addresses |
| Q5 | Audit reads (open a user's details) | Not in 0.1 (volume, and the audit page itself is not audited); an option later if a host needs access logs |
| Q6 | Paging: offset with optional total, or a cursor | Offset + optional `TotalCount` + `HasMore` in 0.1 |
| Q7 | User ID in the path or in the query string | Path with percent-encoding only if spike S2 passes; else the query string `/users/{type}/details?id=...`. Result: query string (S2: an ID with the text `%2F` does not round-trip in the path) |
| Q8 | Start PR 1 before #7 PR 3 (the modules plan says #8 starts after it) | Yes: PR 1 needs only merged code; PR 2 waits for #45, PR 3 for #7 PR 3 |
| Q9 | Reason: required for which writes | Required for block, unblock, reset password and change email; optional for a profile edit |
| Q10 | Store timeout | Per user type, default 30 seconds, 1 second to 5 minutes |
| Q11 | Bulk reset password | No: row only (a bulk reset sends many messages and is a phishing-like pattern for users) |
| Q12 | Default grants | `read` to Admin and Manager; writes to Admin only; SuperAdmin gets all |

## 17. PR split

1. **Spike** S1 to S3 (no PR to `main`); results in section 14.
2. **PR 1: contract, registration, list.** All public types of section 13; `AddUserStore` and
   `AdminUserTypeOptions`; start checks V20 to V26 and the V17 extension; permissions and the menu
   link; the per-type page attribute and route view check; `AdminUserService` reads (child scope,
   timeout, errors); the list page; fake stores and the test host scenario; deny matrix for the
   list page. ADR-0007 amendment (registration on the builder, capability interfaces),
   `docs/architecture.md` "App users", module guide "User stores" (first part). Needs only merged
   code.
3. **PR 2: detail, edit, change email.** Detail page with the `AdminUserTabs` host (needs #7 PR 2,
   #45), profile edit form and `UpdateProfileAsync`, change email dialog and
   `RequestEmailChangeAsync`, audit of both writes with the result mapper, PII shape tests, tab
   cases in the deny matrix.
4. **PR 3: actions.** Block, unblock and reset password definitions per capability; the action
   bar on the list (row and bulk) and on the detail page (needs #7 PR 3); bulk tests; rest of the
   guide. Closes #8.

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry,
`PublicAPI.Unshipped.txt` lines, docs updated where this plan adds a detail.

## Revision log

- Round 1: first version for plan review.
- Round 2 (plan review CHANGES, 2 🔴, 1 🟠, 1 🟡): type scope rule on every store member, a
  `FindAsync` guard before writes and tabs, #9 per-type predicate, two-key test and deny-matrix
  row (section 3); search text and Text filters out of the URL (sections 6, 10); per-type page
  rule `AdminPageAccess.UserType` fails closed, route-value overload, permission from the catalog
  key (section 6); the child scope also gets the remote IP (section 9). Also: `Url` values render
  as links only for http, https, mailto; `NotifiesOldEmail` for the email change; timeouts surface
  for a store that ignores cancellation. Q1 to Q12 recorded as decisions.
- Spikes (PR 1): S1 and S3 pass; S2 moves the detail page to `/users/{type}/details?id=...` (Q7).
- PR 1 changes: the field kinds `Integer` and `Decimal` are `WholeNumber` and `DecimalNumber`
  (analyzer CA1720 refuses a member name that is a type name, and no rule is suppressed). The V17
  extension checks the user tabs of #45 (merged before PR 1); the actions get it with #7 PR 3.
  An unknown user type shows the not-found content in the layout with status
  200: a status change in the middle of a page render ends the response. The menu group Users
  has the order 1100 (after Administration, 1000).
- PR 2 changes: the change email "dialog" is an inline form on the detail page (the layout has no
  dialog provider; the action bar uses the same inline pattern). `WriteAroundAsync` runs inside
  the child scope and its timeout (the audit log of that scope, with the copied admin context),
  so the `failed` reason is the store's own exception type (`TaskCanceledException` for a
  timeout); for a store that ignores the token, the result entry is written when the call ends,
  with its real result, instead of `failed` at the timeout. The "Change email" button shows also
  when only the MFA step is missing (new internal `AdminAuthorization.CheckAsync`), so the click
  reaches the step-up page. The `invalid` audit reason names only declared field keys:
  `invalid (plan, score)`. Invalid input to a write is an `ArgumentException` from the service
  (the page checks first).
- PR 3 changes: the action runner audits a failure with `AdminActionResult.Message` as the
  reason, so an internal `AdminActionResult.AuditReason` (no public API change) lets the user
  actions audit the error code (`not_found`, `invalid`, `conflict`, `rejected`, section 8) while
  the admin sees the store message (in the strings of the type) or a general text. A not-found
  result always shows the general text. `AdminActionResult` has no `before`, so block and
  unblock audit only `after` `{ "blocked": bool }` (section 7 named a `before` too). The action
  calls new service methods `SetBlockedAsync` and `SendPasswordResetAsync`: they check
  `users.<key>.read` and the action permission again on the database path and use the
  `FindAsync` guard and the child scope, but write no audit entry (the runner writes it). A
  store exception or timeout inside an action is a returned failure, not an exception: the admin
  sees the write error or timeout text (section 9) and the audit reason is the store's own
  exception type, as for the other writes; the timed-out run is audited at the timeout. The
  block result has no message (identity plan Q11): a success shows a general text per action.
  The list shows the selection column and the bulk bar only when the admin may run a bulk action
  of the type, and the actions column only for a row action; the selection is the checked users
  of the current page. After a run the list loads again and keeps its rows until the new page
  arrives, so a row bar keeps its result. The V17 extension now checks the user type of actions.
- PR 3 review round 1: the list rows are keyed by user ID, so a search skips a repeated ID in a
  page with the bad-data warning (section 9) instead of a render error.
