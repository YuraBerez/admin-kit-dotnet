# Subscriptions module (`AdminKit.StoreBilling`)

`AdminKit.StoreBilling` is the admin UI for
[StoreBilling.Entitlements](https://github.com/YuraBerez/store-billing-dotnet). Use it to see and
change the catalog (store products → entitlements → features), to see the purchases and access of
a user, to grant or revoke manual access, and to see the store notifications that your worker
could not process.

The access rules stay in StoreBilling. AdminKit computes no access state and keeps no billing data
of its own. It writes only audit entries.

## Install

```bash
dotnet add package AdminKit.StoreBilling
```

The package references `AdminKit` and `StoreBilling.Entitlements` (version range
`[0.3.0, 2.0.0)`, tested with 0.3.0 and 1.0.0), which brings the `StoreBilling` core package. It references no store SDK. You
add the store packages that you use (`StoreBilling.AppStore`, `StoreBilling.GooglePlay`,
`StoreBilling.Stripe`) and an entitlements store yourself.

StoreBilling is 0.x, so a minor version can break its API. A new StoreBilling minor version comes
with a new AdminKit version.

## EF Core store by StoreBilling version

The call that selects the EF Core entitlements store depends on the StoreBilling version:

- **StoreBilling 0.3.x:** reference `StoreBilling.Entitlements.EntityFrameworkCore`, call
  `ApplyStoreBillingEntitlements(...)` in `OnModelCreating`, and register the store with
  `UseEntityFrameworkCoreStore<TContext>()`.
- **StoreBilling 1.x:** `UseEntityFrameworkCoreStore<TContext>()` is removed. Reference the package of your
  database (`StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql`, `.SqlServer` or `.Sqlite`). Call
  `ApplyStoreBillingEntitlementsForPostgreSql(...)` in `OnModelCreating` and register the store with
  `UsePostgreSqlStore<TContext>()`. The store call of each package is `UsePostgreSqlStore<TContext>()`
  (`.PostgreSql`), `UseSqlServerStore<TContext>()` (`.SqlServer`) or `UseSqliteStore<TContext>()`
  (`.Sqlite`).

## Register

Two calls have the name `AddStoreBilling`. They have different receivers:

- `IServiceCollection.AddStoreBilling()` (StoreBilling) registers the SDK.
- `AdminKitBuilder.AddStoreBilling(...)` (this package) adds the admin module.

```csharp
// 1. StoreBilling: the stores that you use, the catalog, and an entitlements store.
builder.Services.AddStoreBilling()
    .AddAppStore(...)
    .AddGooglePlay(...)
    .AddEntitlements(e => e
        .AddFeature("offline_maps")
        .AddEntitlement("premium", "offline_maps")
        .MapProduct(Store.AppStore, "com.example.premium.monthly", "premium")
        .UseEntityFrameworkCoreStore<ShopDbContext>(seedCatalogIfEmpty: true)); // StoreBilling 0.3.x; see below for 1.x

// 2. AdminKit with a user type and the billing module.
builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString)) // or UseSqlServer, UseSqlite
    .AddUserStore<CustomerStore>("customer", t => t.DisplayName = "Customers")
    .AddStoreBilling(b => b
        .MapUserType("customer")
        .UseDeadLetters<NotificationDeadLetterStore>());
```

`configure` runs at once. A second `AddStoreBilling` on the same builder stops the start (the
module ID `billing` is used twice).

| Option | Rule |
|---|---|
| `MapUserType(userType, subjectType = "user")` | Shows the "Subscriptions" tab for this AdminKit user type. See "Users and subjects" |
| `UseDeadLetters<TStore>()` | Registers your dead-letter store (scoped) and adds the "Dead letters" page. Once only |
| `OperationTimeout` | Timeout of one StoreBilling or dead-letter store call: 1 second to 5 minutes. Default 30 seconds |

Start checks:

- `IEntitlementService` and `IEntitlementStore` must be registered (call
  `services.AddStoreBilling().AddEntitlements(...)` with a store). Otherwise the start fails with
  the other AdminKit start errors.
- A mapped user type must be registered with `AddUserStore` (or `AddIdentityUsers`).
- Without an `IEntitlementCatalogStore`, the start logs an Information message: the catalog is
  read-only in the admin.

## Users and subjects

StoreBilling keys access by `EntitlementSubject(Type, Id)`. The module maps each AdminKit user
type to one subject type:

```text
AdminUserRef("customer", "42")  →  EntitlementSubject("user", "42")
```

- **The subject ID is the AdminKit user ID, unchanged.** Your app must use the same ID when it
  calls `ApplyAsync`, `GrantAsync` or `HasFeatureAsync`. If your subjects use another ID, the tab
  shows no data.
- The default subject type is `EntitlementSubject.DefaultType` (`"user"`). Give another subject
  type for a second user type: two user types cannot share one subject type, because then the tab
  of one type would show the grants of the other.

## Permissions

| Permission | Default roles | Needs MFA | Allows |
|---|---|---|---|
| `billing.read` | Admin, Manager | no | Catalog page, "Subscriptions" tab, dead-letter page |
| `billing.grant` | Admin | yes | Grant and revoke manual access |
| `billing.catalog` | none (SuperAdmin only) | yes | Add, change and remove products, entitlements and features |

Every write also needs `billing.read`. A page shows a write control only when the admin has the
permission. When you relax the MFA rule and the admin's session has no MFA, the control is hidden.

## Catalog

The catalog page (`/billing/catalog`) shows the products, the entitlements and the features.

- **Editable** when you register an `IEntitlementCatalogStore` (the in-memory store and the EF Core
  store are both catalog stores). An admin with `billing.catalog` adds, changes and removes rows.
- **Read-only** with only the in-code catalog. The page says that the catalog comes from the
  application code.

Rules of an edit:

- A product is a reference by ID. AdminKit never calls a store and does not create products in App
  Store Connect, Google Play Console or Stripe. You type the product ID.
- An empty plan ID or offer ID means "any".
- **Stripe.** The product ID is the Stripe product (`prod_...`), and the plan ID is the Stripe price
  (`price_...`; empty means any price of the product). Stripe has no offers, so the form hides the
  offer field. An add with a `price_...` product ID, or with an offer ID, is refused. A change or a
  remove of an older row is not checked this way. Stripe purchases and subscriptions show in the
  purchases card with the full store key (`sub_...`, `pi_...`), and give access by the same
  rules as the other stores.
- A key and a product tuple (store, product, plan, offer) do not change after the add. A rename is a
  remove and an add; grants of the old key then stop giving access.
- A row that another row uses cannot be removed.
- One change is one save, with the catalog version that the page showed. If another admin saved
  first, nothing is saved and the page loads the catalog again.
- **Cache time.** StoreBilling clears the catalog cache of this instance only. Other instances use
  the change after `EntitlementOptions.CatalogCacheDuration` (default 30 seconds).
- **EF Core seed warning.** With an EF Core store (`UseEntityFrameworkCoreStore<TContext>()` on 0.3.x, `UsePostgreSqlStore<TContext>()`, `UseSqlServerStore<TContext>()` or `UseSqliteStore<TContext>()` on 1.x) and an in-code catalog,
  the in-code catalog is only the seed of an empty database. After an admin edit, StoreBilling logs
  a Warning (event 6011, "catalog differs from the seed") once per process. This is expected. To
  stop it, keep the in-code catalog equal to the stored one, or remove the in-code definitions after
  the first seed.

## Subscriptions tab

The user detail page of a mapped user type gets the "Subscriptions" tab (`billing.read`). It has
three cards: access now, store purchases and manual grants (25 rows a page).

- **Grant** (`billing.grant`): an entitlement of the catalog, a start (now or later, UTC), an
  optional end, and a required reason (1 to 500 characters). A grant without an end needs a
  confirmation.
- **Revoke** (`billing.grant`): an active or scheduled grant, with a required reason (1 to 500
  characters). AdminKit first finds the grant among the user's own grants, so the grant of another
  user is "not found".
- `GrantedBy` and `RevokedBy` are `admin:<admin ID>`, a stable ID, not a name or an email. The
  prefix tells admin grants from the grants of your own code.
- **The reason** goes into StoreBilling and the audit log as the admin wrote it. Write a ticket
  reference, not personal data.
- A write that did not finish in the timeout can still have happened. The tab says so and loads the
  grants again.

## Dead letters

StoreBilling keeps no notifications. Your app owns the notification inbox and its dead-letter
queue (see the StoreBilling host integration guide, "Inbox pattern"). To show the dead letters in
the admin, implement `IAdminBillingDeadLetterStore` over your queue and register it with
`UseDeadLetters<TStore>()`.

```csharp
public sealed class NotificationDeadLetterStore(ShopDbContext db) : IAdminBillingDeadLetterStore
{
    public async Task<AdminBillingDeadLetterList> ListAsync(AdminBillingDeadLetterQuery query, CancellationToken cancellationToken)
    {
        var rows = db.InboxRows.AsNoTracking().Where(r => r.DeadLetteredAt != null);
        if (query.Store is { } store)
        {
            rows = rows.Where(r => r.Store == store);
        }

        var page = await rows
            .OrderByDescending(r => r.DeadLetteredAt)
            .Skip(query.PageIndex * query.PageSize)
            .Take(query.PageSize + 1)
            .Select(r => new AdminBillingDeadLetter
            {
                Id = r.Id.ToString(),
                Store = r.Store,
                Environment = r.Environment,
                NotificationId = r.NotificationId,
                ReceivedAt = r.ReceivedAt,
                DeadLetteredAt = r.DeadLetteredAt,
                Attempts = r.Attempts,
                LastError = r.LastErrorCode, // a short code, not the exception message
            })
            .ToListAsync(cancellationToken);

        return new AdminBillingDeadLetterList
        {
            Items = page.Take(query.PageSize).ToList(),
            HasMore = page.Count > query.PageSize, // or set TotalCount
        };
    }
}
```

Contract:

- `PageIndex` is zero-based. `PageSize` is 25, 50 or 100 from the page (1 to 100). Return at most
  `PageSize` items, the newest first.
- Set `TotalCount` when you can count cheaply. Otherwise leave it null and set `HasMore`.
- `Id` is your row ID, 1 to 200 characters. AdminKit skips an item with an empty or longer ID, and
  drops items after `PageSize`, each with a warning log.
- The store is resolved in a new scope for each call and cancelled after `OperationTimeout`.

The page (`/billing/dead-letters`, `billing.read`) shows: received at, store, environment, kind,
notification ID (the first 200 characters), attempts, dead lettered at and the last error (the
first 2,000 characters, as plain text). It has a store filter and paging. **It is view only**: there is no requeue or discard
in this version. Fix the cause, then requeue the notification with your own tools.

Without `UseDeadLetters`, the menu has no "Dead letters" item, and the page says that dead letters
are not set up.

## Audit

Every write is audited with an `attempted` entry, then `succeeded` or `failed`. Reads are not
audited.

| Write | Action | Target |
|---|---|---|
| Grant | `billing.grants.create` | the user type key and the user ID |
| Revoke | `billing.grants.revoke` | the user type key and the user ID |
| Catalog change | `billing.catalog.update` | `billing_catalog` |

Failure reasons: `not_found`, `invalid`, `conflict` (a stale catalog version, or a grant that is
already revoked), or the exception type name. The grants show on the "History" tab of the user.

## Security and personal data

- Every service call checks the permission first, also when a page already checked it.
- The subject comes from the module's mapping of a user that AdminKit already found. The browser
  never sends a subject type.
- **Google Play purchase tokens** (the store key of a Google Play grant) are never shown, logged or
  audited. The tab shows "Google Play purchase" and the last 4 characters only.
- App Store and Stripe store keys (original transaction ID, subscription ID) are shown, because
  support needs them to find the purchase in the store console. They are not logged or audited.
- The **account token** of a grant is never shown, logged or audited.
- **Dead letters** have no payload member. Do not put a payload, a token, an email or other
  personal data in `LastError` or `NotificationId`.
- Logs hold the operation, the user type, the user ID and the exception. They never hold a store
  key, an account token, a reason or a catalog display name.
- The module adds no endpoint outside the admin.

## Known limits

These come from the StoreBilling 0.2 API. AdminKit works around them now.

| Limit | Effect | StoreBilling issue |
|---|---|---|
| No list of the products seen in store grants | No product import: you type the product IDs | [store-billing-dotnet#52](https://github.com/YuraBerez/store-billing-dotnet/issues/52) |
| A revoke takes only a grant ID | AdminKit reads at most 1,000 of the user's grants to check the owner before a revoke | [store-billing-dotnet#51](https://github.com/YuraBerez/store-billing-dotnet/issues/51) |
| No count of grants by entitlement or product | A remove warns without numbers | [store-billing-dotnet#53](https://github.com/YuraBerez/store-billing-dotnet/issues/53) |
| The reason limit (500) is not public | AdminKit repeats the limit | [store-billing-dotnet#53](https://github.com/YuraBerez/store-billing-dotnet/issues/53) |
| The EF Core store logs event 6011 after an admin edit | One warning per process (see "Catalog") | none yet |

Not in this version: Stripe customer and invoice views and links to the Stripe Dashboard, requeue of a dead letter,
bulk grants, a list of all grants, and changes of a store purchase (refund, cancel, extend).
