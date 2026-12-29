# Implementation plan: subscriptions module (#12)

- Issue: #12 (Subscriptions module, package `AdminKit.StoreBilling`, milestone v0.2)
- Status: round 1, for plan review. No code yet. Section 16 lists the decisions and the open
  questions (with a recommended answer).
- Fixed decisions: ADR-0006 (module API), ADR-0007 (user stores per type; the module reads app
  users only through `AdminUserRef`), ADR-0008 (`AdminKit.StoreBilling` references `AdminKit`, the
  `StoreBilling` core package and `StoreBilling.Entitlements`, and no store SDK), ADR-0009 and
  ADR-0010 (public API), `docs/architecture.md` ("Subscriptions data (v0.2)": the module is the
  admin UI for `StoreBilling.Entitlements`; manual grants and store purchases are combined in the
  SDK, so AdminKit adds no access rules of its own).
- Builds on merged code only: `AdminKitBuilder.AddModule(IAdminModule)`, `IAdminModuleBuilder`
  (`AddPermission`, `AddPages`, `AddMenuGroup`, `AddMenuItem`, `AddUserTab`, `UseStrings`),
  `AdminUserRef`, `IAdminAuthorization`, `IAdminContext`, `IAdminAuditLog.WriteAroundAsync` with a
  result mapper, `AdminAuditEntry`, `AdminAuditResult`, the user tab host and its error boundary
  (#7, #8). The module needs no change to `AdminKit` or `AdminKit.Abstractions`.
- SDK: `StoreBilling` and `StoreBilling.Entitlements` **0.2.0** (store-billing-dotnet#37, shipped).
  This plan uses only their public API. Section 14 lists what the SDK does not give (SDK gaps,
  separate SDK issues).

## 1. Scope

| In #12 (0.2) | Notes |
|---|---|
| New package `AdminKit.StoreBilling` (Razor Class Library) | Section 2 |
| `AdminKitBuilder.AddStoreBilling(configure)`: the `billing` module, user type mapping, start checks | Section 4 |
| Permissions `billing.read`, `billing.grant`, `billing.catalog` | Section 5 |
| Catalog page: store products for mapping only (manual entry by product ID), entitlements, features; edit through `IEntitlementCatalogStore` | Section 6 |
| User tab "Subscriptions": access summary, store purchases and subscriptions with their state, manual grants | Section 6 |
| Manual grant (entitlement, start, optional end, required reason) and revoke (required reason) | Sections 6, 7 |
| Dead-letter view of store notifications, through a small host contract (the SDK has no inbox) | Sections 3, 6 |
| Audit of every write with `WriteAroundAsync` | Section 8 |
| Host guide, architecture, README, sample | Section 15 |

| Not in #12 | Why, and the owner |
|---|---|
| Create or edit products in App Store Connect, Google Play Console or Stripe | Non-goal (architecture "Goals and non-goals") |
| Read-only import of products | The SDK has no list of observed products (gap G1). Manual entry covers the issue ("manual or a read-only import"). Import comes after G1 |
| Stripe-only views (customer, invoices, Stripe links) | #13 (0.3) adds the Stripe catalog mapping only (see [stripe.md](stripe.md)). Customer and invoice views and Dashboard links are not planned |
| Requeue or discard a dead letter | No write in 0.2 (decision D7). A later optional capability interface, with its own permission |
| Change a store purchase (refund, cancel, extend, move to another user) | A store operation, not an admin mapping. The SDK has no such API |
| Bulk grants, a grant list over all users, reports, dashboard widgets | No 0.2 user. The SDK lists grants per subject only |
| Delete a subject's billing data (`IEntitlementStore.DeleteSubjectAsync`) | An erasure flow that the host owns, as user delete (users plan) |
| Own tables or migrations | The SDK keeps the catalog and the grants in the host `DbContext` (SDK ADR-0007) |

## 2. Package and dependencies

```text
src/AdminKit.StoreBilling/
  AdminKit.StoreBilling.csproj              Razor SDK; ProjectReference AdminKit;
                                            PackageReference StoreBilling.Entitlements [0.2.0, 0.3.0)
  AdminKitBuilderStoreBillingExtensions.cs  public: AddStoreBilling
  AdminStoreBillingOptions.cs               public options
  DeadLetters/IAdminBillingDeadLetterStore.cs and its data types (public)
  BillingModule.cs                          internal IAdminModule (Id "billing")
  BillingService.cs                         internal: the only path from the UI to the SDK
  Pages/ (catalog, dead letters), Tabs/ (subscriptions tab), Resources/
  PublicAPI.Shipped.txt / PublicAPI.Unshipped.txt
tests/AdminKit.StoreBilling.Tests/          unit and bUnit tests
```

- `StoreBilling.Entitlements` brings the `StoreBilling` core package (types `Store`,
  `StoreEnvironment`, `SubscriptionStatus`, `PurchaseState`, `LineItem`, `NotificationKind`). Both
  target `net8.0;net10.0`; their `Microsoft.Extensions.*` 8.x references unify with the shared
  framework of `net10.0`. No other package. ADR-0008 already names these two packages; PR 1 adds
  the version range to the ADR text.
- **Version range `[0.2.0, 0.3.0)`.** The SDK is 0.x, so a minor version can break. A new SDK
  minor version is a reviewed AdminKit change.
- The host adds the SDK registration (`services.AddStoreBilling().AddEntitlements(...)` with a
  store, for example `UseEntityFrameworkCoreStore<TContext>()`) and the store packages that it
  uses. AdminKit never references `StoreBilling.AppStore`, `StoreBilling.GooglePlay`,
  `StoreBilling.Stripe` or `StoreBilling.Entitlements.EntityFrameworkCore`.
- Test-only: `StoreBilling.Entitlements.EntityFrameworkCore` 0.2.0 in the integration test host
  (its EF Core floor, 10.0.0 for `net10.0`, is below AdminKit's Npgsql provider 10.0.4).
- The page assembly holds admin pages only (ADR-0006). Packing: under `src/`, so
  `Directory.Build.props` packs it. `release.yml` checks a fixed package count; PR 1 adds this
  package to that check.

## 3. Concepts

```text
AddAdminKit(...).AddStoreBilling(b => b.MapUserType("customer"))
   │  at the call: AddModule(new BillingModule(options)), module ID "billing"
   │    permissions billing.read / .grant / .catalog
   │    menu group "billing": Catalog, Dead letters (when a dead-letter store is set)
   │    user tab "Subscriptions" for each mapped user type
   ▼
catalog page, subscriptions tab, dead-letter page ──► BillingService (internal, scoped)
                                                       │ permission check first
                                                       │ child DI scope + timeout per SDK call
                                                       │ WriteAroundAsync for writes
                                                       ▼
          host registrations: IEntitlementService, IEntitlementStore,
          IEntitlementCatalogProvider / IEntitlementCatalogStore, IAdminBillingDeadLetterStore
```

- **Subject.** The SDK keys access by `EntitlementSubject(Type, Id)`. The module maps an AdminKit
  user type to one subject type: `AdminUserRef(userType, userId)` →
  `new EntitlementSubject(subjectType, userId)`. The default subject type is
  `EntitlementSubject.DefaultType` (`"user"`). The subject ID is the AdminKit user ID, unchanged.
- **Catalog.** Product → entitlement → feature, the SDK model: `ProductMapping(ProductRef)` with
  `EntitlementKeys`, `EntitlementDefinition(Key)` with `FeatureKeys`, `FeatureDefinition(Key)`.
  `ProductRef` has `Store`, `ProductId`, and optional `PlanId` and `OfferId` (null matches any
  value). A product is a reference by ID; AdminKit never calls a store.
- **Editable or read-only.** When the host registers an `IEntitlementCatalogStore` (in-memory or
  EF Core store), the catalog is editable. With only the in-code catalog (no catalog store), the
  catalog page is read-only and says so.
- **Access rules stay in the SDK.** The tab shows `IEntitlementService.GetAccessAsync`, and the
  state of a row comes from `StoreGrant.GrantsAccess(now)` and `ManualGrant.IsActive(now)`.
  AdminKit computes no access state of its own.
- **AdminKit keeps no billing data.** It writes only audit entries.

### Dead-letter contract

The SDK is stateless for notifications: the host owns the inbox and its dead-letter queue (SDK
host guide, "Inbox pattern"). So the module defines a small read contract, and the host
implements it over its own queue. Namespace `AdminKit.StoreBilling`.

```csharp
/// Reads the dead letters of the host's store notification inbox. Optional. The host implements
/// it and registers it with AdminStoreBillingOptions.UseDeadLetters<TStore>(). It returns no raw
/// payload, purchase token or other secret.
public interface IAdminBillingDeadLetterStore
{
    Task<AdminBillingDeadLetterList> ListAsync(AdminBillingDeadLetterQuery query,
        CancellationToken cancellationToken);
}

public sealed class AdminBillingDeadLetterQuery
{
    public Store? Store { get; init; }                 // null = all stores
    public int PageIndex { get; init; }                // zero-based
    public int PageSize { get; init; } = 25;           // 1 to 100
}

public sealed class AdminBillingDeadLetterList
{
    public required IReadOnlyList<AdminBillingDeadLetter> Items { get; init; }
    public long? TotalCount { get; init; }             // null: the page uses HasMore
    public bool HasMore { get; init; }
}

public sealed class AdminBillingDeadLetter
{
    public required string Id { get; init; }           // the host's row ID, 1 to 200 characters
    public required Store Store { get; init; }
    public StoreEnvironment? Environment { get; init; }
    public string? NotificationId { get; init; }       // StoreNotification.NotificationId
    public NotificationKind? Kind { get; init; }
    public required DateTimeOffset ReceivedAt { get; init; }
    public DateTimeOffset? DeadLetteredAt { get; init; }
    public int Attempts { get; init; }
    /// A short error text for the admin (at most 2,000 characters are shown). The host must not
    /// put a payload, a token or personal data in it.
    public string? LastError { get; init; }
}
```

The types are `sealed class` with `init` properties (users plan rule), so a later optional
property is not a break. A requeue later is a new interface that extends this one (no break).

## 4. Registration

```csharp
namespace AdminKit;

public static class AdminKitBuilderStoreBillingExtensions
{
    /// Adds the billing module (ID "billing"): permissions, the catalog page, the subscriptions
    /// tab of each mapped user type and, with a dead-letter store, the dead-letter page. The host
    /// registers StoreBilling and its entitlements store itself. Checked when the host starts.
    public static AdminKitBuilder AddStoreBilling(this AdminKitBuilder builder,
        Action<AdminStoreBillingOptions> configure);
}

public sealed class AdminStoreBillingOptions
{
    /// Shows the subscriptions tab for an AdminKit user type. subjectType is the
    /// EntitlementSubject.Type of these users; the subject ID is the AdminKit user ID.
    public AdminStoreBillingOptions MapUserType(string userType,
        string subjectType = EntitlementSubject.DefaultType);

    /// Registers the dead-letter store (scoped) and shows the dead-letter page.
    public AdminStoreBillingOptions UseDeadLetters<TStore>()
        where TStore : class, IAdminBillingDeadLetterStore;

    /// Timeout of one SDK or dead-letter store call: 1 second to 5 minutes. Default 30 seconds.
    public TimeSpan OperationTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
```

Host code:

```csharp
builder.Services.AddStoreBilling()
    .AddAppStore(...).AddGooglePlay(...)
    .AddEntitlements(e => e.UseEntityFrameworkCoreStore<ShopDbContext>());

builder.Services.AddAdminKit(o => o.UseNpgsql(cs))
    .AddUserStore<CustomerStore>("customer", t => t.DisplayName = "Customers")
    .AddStoreBilling(b => b
        .MapUserType("customer")
        .UseDeadLetters<NotificationDeadLetterStore>());
```

- `configure` runs at once; then the extension calls `AddModule(new BillingModule(options))`, so
  the module registers its definitions before the catalog freezes (the `AddUserStore` pattern).
  A second `AddStoreBilling` fails at start with the module ID clash.
- The name is the one in the architecture (`builder.AddStoreBilling(...)`). The SDK's
  `IServiceCollection.AddStoreBilling()` has another receiver, so the two do not clash; the guide
  shows both calls next to each other.
- `BillingModule.Configure`: `UseStrings<BillingStrings>()`, the permissions (section 5),
  `AddPages(typeof(BillingModule).Assembly)`, menu group `billing` ("Billing", order 1200, after
  Users), items Catalog and (with a dead-letter store) Dead letters, and one
  `AddUserTab<SubscriptionsTab>("TabSubscriptions", "billing.read", userType: key)` per mapped
  user type. Services: `TryAddScoped<BillingService>()`.

Start checks:

| # | Check | When |
|---|---|---|
| B1 | `MapUserType`: the user type key matches the user type key rule; a key is mapped once | at the call (`ArgumentException`) |
| B2 | Subject type: not empty, at most 64 characters, no leading or trailing space | at the call |
| B3 | Two user types map to one subject type: refused (one subject space would show the grants of one user type on the tab of another) | at the call |
| B4 | `OperationTimeout` out of range | at the call |
| V17 | The `userType` of each tab is a registered user type (existing check, no new code) | AdminKit start |
| B5 | `IEntitlementService` and `IEntitlementStore` are registered (`IServiceProviderIsService`) | host start (an `IValidateOptions<AdminKitOptions>`, with the AdminKit start checks) |
| B6 | No `IEntitlementCatalogStore`: no failure; an Information log "catalog is read-only in the admin" | host start |
| B7 | The StoreBilling tables can be read (one empty page of manual grants, store grants and, with the statistics queries, the event history) | after host start (`IHostedLifecycleService.StartedAsync`, after the host's own hosted migrations) |

B5 tells the host to call `services.AddStoreBilling().AddEntitlements(...)` with a store. The
check needs the built container, so it is an options validator, not a module definition check. It
validates `AdminKitOptions`, so its error goes into the one start exception of AdminKit.

## 5. Permissions

| Permission | Grant to | Sensitive (MFA) | Allows |
|---|---|---|---|
| `billing.read` | Admin, Manager | no | catalog page, subscriptions tab, dead-letter page |
| `billing.grant` | Admin | yes | grant and revoke manual access |
| `billing.catalog` | None (SuperAdmin only) | yes | add, change and remove products, entitlements and features |

- Names come from the issue, ADR-0005 and the architecture. They are the public contract of the
  module (module guide, "Versions").
- `billing.grant` is sensitive: a grant gives paid access for free. `billing.catalog` is sensitive
  and has no default role: one catalog change can give or remove access for every user with a
  matching purchase (D3).
- Every write also needs `billing.read`: the controls are on read pages.
- **Controls without an MFA session.** A page shows a write control only when
  `IAdminAuthorization.HasPermissionAsync` is true. When a host relaxes the MFA rule and the
  admin's session has no MFA, the check is false and the control is hidden; the merged public API
  cannot tell "missing permission" from "MFA step missing". MFA is required for all admins by
  default, so this case is rare (risk R6, follow-up in section 16).

## 6. Pages and the tab

All routes are under `/billing` (module guide rule 4). Times show in UTC, as on the users pages.

### Catalog `/billing/catalog` (`[AdminPermission("billing.read")]`)

- Three panels: **Products** (store, product ID, plan ID, offer ID, display name, entitlements),
  **Entitlements** (key, display name, features, count of products that map to it), **Features**
  (key, display name, count of entitlements that use it). The catalog version shows in the
  header.
- Read-only banner when no `IEntitlementCatalogStore` is registered: "The catalog comes from the
  application code. Change it there."
- With `billing.catalog` and a catalog store: add, change, remove for each row, as inline forms
  (the users pages use the same pattern; the layout has no dialog provider).
  - Product: store (`AppStore`, `GooglePlay`, `Stripe`; Q1), product ID (trimmed, 1 to 200
    characters), plan ID and offer ID (optional; empty means "any", stored as null), display name
    (optional, at most 200), entitlements (multi-select from the catalog). The tuple
    (store, product, plan, offer) is unique.
  - Entitlement and feature: key (`^[a-z0-9][a-z0-9._-]{0,63}$`, the SDK rule), display name,
    features (for an entitlement). A key does not change after it is added: a rename is a remove
    and an add, and the form says that grants of the old key stop giving access.
  - Remove: refused while a reference exists ("Used by entitlement premium"), checked before the
    save. A remove of an entitlement warns: "Manual grants and purchases of this entitlement stop
    giving access." The SDK cannot count them (gap G3).
  - An optional reason (at most 500 characters) for the audit.
- **Save.** One change = one save: read the catalog (`GetCatalogAsync`), apply the change, build
  it with `EntitlementCatalog.Create(features, entitlements, products)`, then
  `SaveCatalogAsync(catalog, expectedVersion)` with the version that the page showed. `false` →
  "The catalog changed. It was loaded again; make your change again." A
  `StoreConfigurationException` from `Create` cannot happen after the page checks; if it does, it
  shows as invalid input with the SDK text, and the audit has `failed` / `invalid`.
- After a save: "Saved. Other application instances use the change within the catalog cache time
  (`EntitlementOptions.CatalogCacheDuration`, default 30 seconds)." The SDK clears the cache of
  this instance only (risk R4).
- Every change text says: "This changes access for every user with a matching purchase."

### Subscriptions tab (user detail page, `billing.read`)

The tab gets `AdminUserRef` only after `FindAsync` of the user store returned the user (users plan
section 3), so the module needs no user lookup. Three cards; each loads after the first render
with its own loading, empty and error state (module guide rule 10).

1. **Access now.** `GetAccessAsync(subject)`: the active entitlements with their end time
   (`ActiveEntitlement.EndsAt`, "no end" for null) and source (store purchase or manual grant),
   and the features. `AccessSet.UnknownEntitlementKeys` not empty → a warning: "Grants name
   entitlements that are not in the catalog: ...".
2. **Store purchases.** `IEntitlementStore.ListStoreGrantsAsync(subject, skip, take)`, page size
   25 (take 26 to know if a next page exists). Columns: store, environment (a "Sandbox" chip),
   kind (`GrantKind`), products (`LineItem.ProductId`, plan, offer), state (`SubscriptionStatus` or
   `PurchaseState`), expires, grace period end, "gives access" (`GrantsAccess(now)`), "replaced"
   (`SupersededBy` not null), observed and updated time, and the store key (section 10 masks
   it for Google Play).
3. **Manual grants.** `IEntitlementStore.ListManualGrantsAsync(subject, skip, take)`, page size 25.
   Columns: entitlement, start, end ("no end"), state (active, scheduled, ended, revoked, from
   `IsActive(now)`, `StartsAt`, `EndsAt`, `RevokedAt`), reason, granted by and at, revoked by, at
   and why.
   - **Grant access** (with `billing.grant`): entitlement (select from the catalog), start
     (default now; now or later), end (optional; quick choices 7, 30, 90, 365 days, or a date;
     after the start), reason (required, 1 to 500 characters after trim; the SDK limit). Without an
     end the form asks for a confirmation: "This access has no end. It stays until someone
     revokes it."
   - **Revoke** (with `billing.grant`, on an active or scheduled grant): reason (required, 1 to 500
     characters; the SDK makes it optional, AdminKit requires it, D5) and a confirmation.
   - After a write the three cards load again.

### Dead letters `/billing/dead-letters` (`[AdminPermission("billing.read")]`)

- Server-side table: received at, store, environment, kind, notification ID, attempts, dead
  lettered at, last error (first 2,000 characters, plain text). A store filter and paging (25, 50,
  100; `HasMore` when `TotalCount` is null). No write.
- Without a dead-letter store: the menu item is not registered, and the page shows "Dead letters
  are not set up." Text: "Fix the cause, then requeue the notification with your own tools."

## 7. Writes

`BillingService` (internal, scoped) is the only path from the UI to the SDK. Every method checks
its permissions first (module guide rule 8), so a Blazor event handler cannot skip a check.

| Method | Permissions | SDK call |
|---|---|---|
| `GrantAsync(AdminUserRef, entitlement, startsAt, endsAt, reason)` | `billing.read`, `billing.grant` | `IEntitlementService.GrantAsync(new ManualGrantRequest(subject, key, reason, grantedBy) { StartsAt, EndsAt })` |
| `RevokeAsync(AdminUserRef, grantId, reason)` | `billing.read`, `billing.grant` | ownership check, then `IEntitlementService.RevokeGrantAsync(grantId, revokedBy, reason)` |
| `SaveCatalogChangeAsync(change, expectedVersion, reason)` | `billing.read`, `billing.catalog` | `IEntitlementCatalogStore.SaveCatalogAsync(catalog, expectedVersion)` |

- **Subject from the mapping.** The service builds the subject from the mapped subject type of
  `AdminUserRef.UserType`. A user type without a mapping is "not found"; it never reaches the SDK.
- **Revoke ownership check.** The service finds the grant with
  `IEntitlementStore.FindManualGrantAsync(subject, grantId)` and revokes it with the
  subject-scoped `RevokeGrantAsync(subject, grantId, ...)`, which refuses a grant of another
  subject. Not found → `not_found`, no SDK write (risk R2; gap G2 is closed). `false` from the SDK (already
  revoked) → `conflict`. The lookup runs inside the audited operation, so an attempt on another
  subject's grant is audited as `failed` with `not_found`; the grant data goes into the success
  result (section 8).
- **Granted by.** `GrantedBy` and `revokedBy` are `admin:<IAdminContext.Actor.Id>`: a stable,
  pseudonymous ID, not a name or email. The prefix lets the host tell admin grants from its own
  grants. The tab shows the value as it is.
- **Input checks** (entitlement in the current catalog, start not in the past by more than one
  minute, end after start, reason length, catalog key and reference rules) run before the
  permission check and the SDK call; invalid input writes no audit entry (the runner rule).
- The SDK still checks: `GrantAsync` throws `ArgumentException` for an entitlement that a parallel
  catalog change removed → "The entitlement is no longer in the catalog", audit `failed` /
  `invalid`.

## 8. Audit

Every write goes through `IAdminAuditLog.WriteAroundAsync` with a result mapper (`attempted`, then
`succeeded` or `failed`). Reads are not audited (users plan Q5).

| Write | Action | Target type, ID | Before / after | Reason |
|---|---|---|---|---|
| Grant | `billing.grants.create` | user type key, user ID | after `{ grantId, entitlement, startsAt, endsAt }` | admin reason |
| Revoke | `billing.grants.revoke` | user type key, user ID | before `{ grantId }`; `AdminAuditResult.Succeeded(after: { entitlement, endsAt, revoked: true })` | admin reason |
| Catalog change | `billing.catalog.update` | `billing_catalog`, null | `{ kind, op, item }` before and after (kind `product`, `entitlement`, `feature`; op `add`, `change`, `remove`; item = the row's keys, IDs and display name) | optional reason |

- Grants use the user as the target, so the audit "History" tab of the user shows them next to
  the user writes.
- Mapper failure reasons: `not_found`, `invalid`, `conflict` (stale catalog version, already
  revoked). An exception: `WriteAroundAsync` writes `failed` with the exception type name and
  throws again (merged behavior).
- These shapes hold no personal data: entitlement keys, product IDs and grant IDs only. The admin
  reason goes as it is (audit plan rule 5: a ticket reference, not personal data).

## 9. Errors, timeouts, scopes

- **Child scope per call.** `IEntitlementService` is scoped, and the EF Core stores use the host's
  scoped `DbContext`. In a Blazor circuit a scoped service lives as long as the browser tab. So
  `BillingService` creates an async child scope (`IServiceScopeFactory.CreateAsyncScope`) for each
  SDK or dead-letter call and resolves the SDK services in it. The audit entries are written
  through the circuit scope's `IAdminAuditLog` (its `IAdminContext` is the acting admin); the
  child scope is created inside the operation callback. The SDK reads no `IAdminContext`.
- **Timeout.** A token linked to the caller's token and `OperationTimeout`; the call is awaited
  with `Task.WaitAsync(token)` (the users plan pattern), and the scope is disposed when the call
  ends. Read timeout: "The billing data did not load in time." with retry. Write timeout: "The
  change did not finish in time. It may have happened; load the data again to check." The audit
  has `failed` with the cancel exception type (R9).
- **No double grant.** The SDK has no idempotency key, so the grant form disables its submit button
  while the write runs. After a write timeout the tab reloads the grants list before the form
  allows another submit, so the admin sees a grant that did happen (R9).
- **Exceptions.** Logged at Error with the operation, the user type and the user ID (or the
  catalog), never the reason text. The admin sees a general error text in that card; the tab
  error boundary catches what the card does not (module guide rule 11).
  `AdminForbiddenException` is a denial, not an error.
- **Catalog read fails** (for example the stored catalog JSON cannot be read): the catalog page
  and the grant form show the error; the access and the lists still load.
- **Bad dead-letter data:** an item with an empty `Id` is skipped with a warning; more than
  `PageSize` items are cut with a warning (users plan rule).

## 10. PII and secrets

| Data | Rule |
|---|---|
| Subject ID (= user ID), grant IDs, entitlement keys, product IDs | Shown with `billing.read`; audited; pseudonymous |
| Google Play store key (`StoreGrant.StoreKey`, `LinkedStoreKey`, `SupersededBy` when `Store == GooglePlay`) | A purchase token: never shown, logged or audited. The tab shows "Google Play purchase" and the last 4 characters only. The SDK hides it in `StoreGrant.ToString()` too |
| App Store and Stripe store keys (original transaction ID, subscription ID) | Shown (support needs them to find the purchase in the store console); not logged, not audited |
| `StoreGrant.AccountToken` | Never shown, logged or audited (it binds purchases to the user) |
| Grant reason, revoke reason | Shown; audited as the admin wrote it; never logged |
| Dead letters | The contract has no payload member. `LastError` is host text: the guide says "no payload, token or personal data" |
| Logs | Operation, user type, user ID, exception. Never a store key, account token, reason or catalog display name |

## 11. Security

- Every service method checks its permissions first; writes check `billing.read` and the write
  permission with `EnsurePermissionAsync` before `WriteAroundAsync`.
- The subject comes from the module's mapping of a user type that AdminKit already resolved
  (`AdminUserRef` after `FindAsync`); the UI never sends a subject type.
- Revoke checks that the grant belongs to the subject (section 7).
- Catalog writes use the version check of `SaveCatalogAsync` (no lost update), are sensitive, have
  no default role, and are audited with the changed row.
- No secret path: no store key of Google Play, no account token and no notification payload
  reach the UI, the logs or the audit.
- The module adds no endpoint outside the admin; pages are behind the admin scheme and
  `[AdminPermission]`.

## 12. Tests

A test host scenario `Billing`: the fake user store of #8 (`customer`, `partner`),
`AddStoreBilling(b => b.MapUserType("customer").UseDeadLetters<FakeDeadLetterStore>())`, and the
SDK with `UseInMemoryStore()` and a small catalog. A second scenario uses
`UseEntityFrameworkCoreStore<TestBillingDbContext>()` on the Testcontainers PostgreSQL.

### Unit (`tests/AdminKit.StoreBilling.Tests`)

- Registration: permissions, grants and sensitive flags; menu items with and without a dead-letter
  store; one tab per mapped user type; B1 to B4 at the call; B5 and B6 at host start.
- Subject mapping: default subject type; a custom subject type; an unmapped user type is not found.
- Catalog change building: add, change, remove for each kind; key rule; unique product tuple;
  remove refused while referenced; empty plan or offer becomes null; the result passes
  `EntitlementCatalog.Create`.
- Grant input: start in the past, end before start, reason empty or longer than 500, entitlement
  not in the catalog.
- Revoke ownership: a grant ID of another subject gives `not_found` and no SDK call; an already
  revoked grant gives `conflict`.
- Audit shapes: no store key, no account token, no reason in the logs; mapper reasons.
- Timeout: a slow fake SDK service times out on time; a write timeout shows the "may have
  happened" text.
- Google Play key masking in the purchases view model.

### Components (bUnit)

- Catalog: panels, read-only banner without a catalog store, edit controls only with
  `billing.catalog`, stale version message, remove refused while referenced.
- Tab: three cards with loading, empty and error states; unknown entitlement warning; states of
  manual grants; grant form checks and the no-end confirmation; revoke only on active or scheduled
  grants; controls only with `billing.grant`.
- Dead letters: table, filter, paging with and without `TotalCount`, not-set-up text.

### Integration (`tests/AdminKit.IntegrationTests`)

- Deny matrix over the billing pages (the existing matrix picks up module pages): no roles,
  `billing.read` only, holder; sensitive writes without an MFA session are refused by the service.
- Tab only for `customer`, not for `partner`; a manager with `billing.read` sees the tab, no grant
  control.
- Grant then revoke on the EF Core store: `GetAccessAsync` has the entitlement, then not; the audit
  has `attempted` and `succeeded` for both, target `customer` and the user ID.
- Two admins change the catalog from the same version: the second gets the stale message and
  `failed` / `conflict` in the audit; nothing is lost.
- Child scope: two grants from one circuit use two `DbContext` instances.

## 13. Public API

`AdminKit.StoreBilling` (namespace `AdminKit` for the extension and the options, as
`AdminKit.Identity`; namespace `AdminKit.StoreBilling` for the dead-letter types):
`AdminKitBuilderStoreBillingExtensions.AddStoreBilling`, `AdminStoreBillingOptions`
(`MapUserType`, `UseDeadLetters<TStore>`, `OperationTimeout`), `IAdminBillingDeadLetterStore`,
`AdminBillingDeadLetterQuery`, `AdminBillingDeadLetterList`, `AdminBillingDeadLetter`.

Public `.razor` components: the pages (`CatalogPage`, later the dead-letter page). The Blazor
router finds pages only among exported types, so they are public with `[EditorBrowsable(Never)]`
and their lines in `PublicAPI.Unshipped.txt`; they are not a contract (ADR-0010, amended for this
package).

Internal: `BillingModule`, `BillingService`, the tab, the view models, the mappers,
`BillingStrings`.

No change to the public API of `AdminKit` or `AdminKit.Abstractions`.

## 14. SDK gaps (separate SDK issues; this plan does not depend on them)

| # | Gap | Effect now | Ask |
|---|---|---|---|
| G1 | No list of the products that the store grants contain (distinct `Store`, `ProductId`, `PlanId`, `OfferId`) | No read-only import; manual entry only | `IEntitlementStore.ListObservedProductsAsync(limit)` or a query over store grants |
| G2 | Closed: `FindManualGrantAsync(subject, id)` and the subject-scoped `RevokeGrantAsync` | AdminKit uses both | `FindManualGrantAsync(Guid)`, or a revoke overload that takes the subject and refuses another subject |
| G3 | No count of manual grants or store grants by entitlement key or product | A remove only warns, without numbers | A count query by entitlement key and by product |
| G4 | The manual grant reason limit (500) is an internal constant | AdminKit repeats 500 | A public constant (for example `ManualGrantRequest.MaxReasonLength`) |
| G5 | The EF Core catalog store logs "catalog differs from the seed" (event 6011) once per process after an admin edit when the host keeps a code catalog | One warning per start | A seed-only option without the diff warning, or a guide note |

## 15. Docs

- `docs/architecture.md`: "Subscriptions data (v0.2)": no tables and no migrations (the SDK
  stores the data in the host `DbContext`), so the history table example
  `admin.__migrations_history_billing` goes; the subject mapping; the dead-letter contract.
  "Packages": the version range.
- ADR-0008: the SDK version range `[0.2.0, 0.3.0)`.
- Host guide (new `docs/store-billing.md`, linked from `docs/README.md` and `README.md`):
  registration of the SDK and the module, subject mapping, editable or read-only catalog, catalog
  cache time across instances, the EF seed warning (G5), the dead-letter contract, the permission
  table, the reason rule.
- `README.md` package list, `CHANGELOG.md` `[Unreleased]`, the sample host with the in-memory
  SDK store and one mapped user type.

## Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | One catalog change gives or removes access for many users | Sensitive permission with no default role; warning text on each change; version check; audit with the changed row |
| R2 | Revoke by ID can hit another subject's grant (IDOR) | Ownership check before the SDK call; test; gap G2 |
| R3 | A Google Play purchase token leaks through the UI, logs or audit | Masked in the view model; never logged or audited; unit test |
| R4 | Other instances use the old catalog for up to `CatalogCacheDuration` | The save message says so; guide |
| R5 | The EF store logs a seed warning after admin edits | Guide; gap G5 |
| R6 | Write controls are hidden when the host relaxed MFA and the session has no MFA | Rare (MFA is the default); follow-up: a public permission check that returns the denial reason (AdminKit issue) |
| R7 | A StoreBilling minor version breaks the API | Range `[0.2.0, 0.3.0)`; an SDK update is a reviewed change |
| R8 | The host's subject IDs are not the AdminKit user IDs, so the tab shows no data | Guide states the rule; a subject ID mapping can come later as an optional delegate (no break) |
| R9 | A timed-out write can have happened, but the audit says `failed` | UI text "may have happened"; a repeated revoke gives `conflict`; the grant form is disabled during a write and reloads the grants after a timeout |
| R10 | Two `AddStoreBilling` names (SDK and AdminKit) confuse a host | Different receivers; the guide shows both calls |

## 16. Decisions and open questions

| # | Question | Status | Answer |
|---|---|---|---|
| Q1 | The 0.2 milestone names App Store and Google Play, Stripe is #13 (0.3). The SDK catalog and grants are store-neutral, and a catalog save writes the whole catalog (so Stripe rows must survive it). Show and edit `Store.Stripe` rows in 0.2? | **Open** | Recommended: yes, as generic rows in the catalog and the tab (no extra code, and no lost rows); Stripe-only views stay in #13 |
| D1 | Module ID and routes | Decided | `billing`, routes under `/billing` |
| D2 | Subject mapping | Decided | Per user type, default subject type `"user"`, subject ID = user ID; two user types cannot share a subject type (B3) |
| D3 | Default grants and MFA | Decided | `read` → Admin, Manager; `grant` → Admin, sensitive; `catalog` → no role (SuperAdmin), sensitive |
| D4 | Grant and revoke: user action or form | Decided | Inline forms in the tab: an action takes only a reason, and a grant needs an entitlement and dates (module guide rule 14) |
| D5 | Revoke reason | Decided | Required (1 to 500), as every other access write; the SDK allows null |
| D6 | Product import | Decided | Manual entry in 0.2; import after gap G1 |
| D7 | Dead letters: view or also requeue | Decided | View only in 0.2 (the issue asks for a view); requeue later as an optional capability with its own permission |
| D8 | Catalog without a catalog store | Decided | Read-only page, no start failure (B6) |
| D9 | Grant start in the past | Decided | Not allowed (one minute tolerance): a back-dated grant gives a wrong history; a future start is allowed |
| D10 | `GrantedBy` value | Decided | `admin:<admin ID>`, not a name or email |
| D11 | Write controls without an MFA session | Decided | Hidden (merged public API only); follow-up for a public denial reason (R6) |

## 17. PR split

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` `[Unreleased]` entry,
`PublicAPI.Unshipped.txt` lines, docs updated where this plan adds a detail.

1. **PR 1: package, registration, catalog read.** `src/AdminKit.StoreBilling` and its test
   project; `release.yml` package count; ADR-0008 range; `AddStoreBilling`, options, B1 to B6;
   `BillingModule` (permissions, menu, pages); `BillingService` reads with child scope, timeout and
   errors; catalog page read-only; test host scenario with the in-memory SDK store; deny matrix rows.
2. **PR 2: catalog edit.** Catalog change building and checks, `SaveCatalogChangeAsync` with the
   version check and audit, edit forms, stale-version flow, the EF Core scenario and the
   two-admin conflict test.
3. **PR 3: subscriptions tab.** Access card, store purchases card with masking, manual grants
   card, grant and revoke with the ownership check and audit, integration grant-then-revoke test.
4. **PR 4: dead letters and docs.** Dead-letter contract, page and menu item; host guide,
   architecture, README, sample. Closes #12.

PR 2 and PR 3 only need PR 1, so they can be reviewed in parallel.

## Revision log

- Round 1 (2026-12-05): first version for plan review.
- Round 2 (plan review APPROVED with 2 🟡): the revoke ownership lookup runs inside the audited
  operation and the grant data goes into the success result (sections 7, 8); the grant form
  blocks a double submit and reloads the grants after a write timeout (section 9, R9). Q1
  decided: Stripe rows are shown and edited as plain rows; Stripe-only screens stay in #13.
- PR 1 (implementation): deviations from the plan text. (1) The pages are public `.razor`
  components, not internal: the Blazor router finds pages only among exported types. As the
  AdminKit pages, they have `[EditorBrowsable(Never)]` and their lines in `PublicAPI.Unshipped.txt`;
  ADR-0010 is amended so that `src/AdminKit.StoreBilling` also sets `NoWarn RS0041` (section 13).
  (2) B5 and B6 run as an `IValidateOptions<AdminKitOptions>` (as the AdminKit and Identity start
  checks), not as `ValidateOnStart` of `AdminStoreBillingOptions`, so their errors go into the one
  start exception (section 4). (3) The test host uses the setting `AdminKit:Billing` (`true`,
  `in-code`, `module-only`), not a `Scenario` value: `Scenario` selects the host pipeline
  (section 12). (4) `UseDeadLetters<TStore>()` comes with PR 4 and the user tab with PR 3, so
  `MapUserType` only records the mapping in PR 1 (no V17 check yet). (5) The options constructor
  is internal: only `AddStoreBilling` creates the options.
- PR 2 (implementation): sections 4 (B5 row) and 13 now state the PR 1 decisions. Deviations and
  details: (1) A change of a product keeps its tuple (store, product, plan, offer), as a key of an
  entitlement or a feature: the change form edits the display name and the entitlements; another
  tuple is a remove and an add (section 6). (2) The service reads the stored catalog
  (`IEntitlementCatalogStore.GetCatalogAsync`) after the permission check and before the audit
  entry: that read gives the audit `before` row. A version that is not the page's version is a
  `conflict` in the audited operation, without an SDK save (section 7). (3) Only the form checks
  (lengths, key rule, reason) are input checks without an audit entry. The checks that need the
  catalog (row not found, key or tuple already there, remove while referenced, unknown reference,
  `EntitlementCatalog.Create` refusal) run in the audited operation and give `failed` with
  `not_found` or `invalid` (sections 7, 8). (4) A failed result entry has the mapper code as its
  reason (`conflict`, `not_found`, `invalid`); the attempted entry keeps the admin reason (merged
  `WriteAroundAsync` behavior). (5) After a write timeout the page closes the form and loads the
  catalog again, with the "may have happened" text (section 9). (6) The EF Core scenario is the
  test host setting `AdminKit:Billing` = `ef` with a `TestBillingDbContext` (tables prefix
  `billing_`, created by the test); the package `StoreBilling.Entitlements.EntityFrameworkCore`
  is in the test host only (section 12). (7) `AdminKit.IntegrationTests` gets
  `InternalsVisibleTo` to call `BillingService` in a circuit scope, as the users tests do.
- PR 2 review round: (1) The catalog save follows section 9: the audited operation creates the
  child scope and starts the timeout, so the timeout covers only the store and a timeout writes
  its `failed` entry (the cancel exception type) before the save throws. (2) The add, change and
  remove forms are the component `CatalogEditForm`; the page gives it a `CatalogEditRequest`
  (catalog, start values, reload, close) as a cascading value, because a public component cannot
  have a parameter of an internal type. The component is public as the pages are
  (`[EditorBrowsable(Never)]`, its lines in `PublicAPI.Unshipped.txt`).
- PR 3 (implementation): deviations and details. (1) AdminKit registers a component type once in
  a slot, so one `AddUserTab<SubscriptionsTab>` for each mapped user type (section 4) fails with
  two or more mapped types. The first mapped type gets `SubscriptionsTab`, each next one a
  private derived type, and `MapUserType` refuses a ninth user type. V17 now checks every mapped
  user type (start failure when it is not registered). (2) The tab is a public `.razor` component
  with `[EditorBrowsable(Never)]` and its lines in `PublicAPI.Unshipped.txt`, as the pages: Razor
  makes a component public; it is not a contract (section 13). Its title key is
  `BillingSubscriptionsTab`. (3) The service maps the SDK data to view models before the UI
  (`AccessView`, `StoreGrantRow`, `ManualGrantRow`): no `StoreGrant` with a Google Play token or
  an account token reaches the tab. A Google Play key shorter than 12 characters shows no
  characters (section 10). (4) The entitlement check of a grant is not a separate input check:
  the form offers only catalog keys, and the SDK refusal in the audited operation gives
  `failed` / `invalid` (section 7). The grant audit has `{ entitlement, startsAt, endsAt }` in the
  attempted entry and `{ grantId, entitlement, startsAt, endsAt }` in the success result (the ID
  exists only after the SDK call). (5) A revoke of a grant that is already revoked is `conflict`
  without an SDK call; an unmapped user type is "not found" without an audit entry. (6) The start
  and end fields are text in `yyyy-MM-dd HH:mm` (UTC); the end defaults to 30 days. (7) The test
  host maps `customer` only with `AdminKit:UserStores` = `true`, because a tab needs a registered
  user type. (8) The plan's "two grants from one circuit use two `DbContext` instances" test is
  covered by the PR 1 child-scope unit tests (every call has its own scope); no separate
  integration test.
- PR 3 review round: (1) replaces PR 3 deviation 1. AdminKit now keys the duplicate tab check
  (V16) on the component and the user type: a component is a tab once per user type, and a
  registration for every user type (null) stays its only registration. `BillingModule` calls
  `AddUserTab<SubscriptionsTab>` once for each mapped user type; the derived slot types and the
  limit of 8 mapped user types are gone. V17 still checks each mapped user type. (2) The grant
  and the revoke follow section 9 as the catalog save (PR 2 review round): the audited operation
  creates the child scope and starts the timeout.
- PR 4 (implementation): deviations and details. (1) The contract has two public constants,
  `AdminBillingDeadLetterQuery.MaxPageSize` (100) and `AdminBillingDeadLetter.MaxIdLength` (200),
  so a host can use the limits of section 3. (2) A second `UseDeadLetters` call throws
  `InvalidOperationException` (one dead-letter store). (3) The service maps the items to internal
  rows before the page: `LastError` is cut to 2,000 characters there, a negative `TotalCount` is
  null, and the warnings for skipped and extra items are log events 1220 and 1221 (section 9).
  (4) The store filter and the page stay in component state, not in the query string. (5) With a
  store, the page shows the requeue text above the table; without one, "Dead letters are not set
  up" names `UseDeadLetters` (section 6). (6) The test host registers its dead-letter store in
  every `AdminKit:Billing` mode except `module-only`; the deny matrix has the dead-letter page.
  (7) The sample host registers StoreBilling with the in-memory store, a small catalog and a
  sample dead-letter store, but maps no user type: the sample on this base has no app user type
  yet (the sample host PR for #10 adds `customer`). A comment shows `.MapUserType("customer")`;
  the line is added when both are merged. (8) The host guide is `docs/store-billing.md`
  (section 15). Gap G5 has no SDK issue yet; the guide lists it as a known limit.
- PR 4 review round: (1) The page catches a failure of a superseded load (not only a cancel), so
  it does not end the circuit; only the newest load shows its error. (2) The service cuts
  `NotificationId` to `AdminBillingDeadLetter.MaxIdLength` (200) characters, as it cuts
  `LastError`. (3) The sample host PR (#10) is merged, so the sample maps `customer`
  (`.MapUserType("customer")`); this closes PR 4 deviation 7.
