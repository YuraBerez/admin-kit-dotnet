# Implementation plan: Stripe in the subscriptions module (#13)

- Issue: #13 (Stripe in the subscriptions module), milestone 0.3.
- Status: plan, before review. No code yet.
- Builds on: [subscriptions.md](subscriptions.md) (Q1: Stripe rows show as generic rows since
  0.2), ADR-0008 (dependency policy), StoreBilling 0.2.x (`Store.Stripe`, `ProductRef`,
  `StoreGrant`, `GrantKind`, `StoreGrant.GrantsAccess`).

## Acceptance criteria and scenarios

| ID | Given / When / Then |
|---|---|
| S1 | Given the catalog form, when the admin selects Stripe, then the fields are "Product ID (prod_…)" and "Price ID (price_…, empty means any price)", and the offer field is not shown |
| S2 | Given Stripe, when the admin adds product `prod_A` with price `price_M`, then the save writes `ProductRef { Store = Stripe, ProductId = "prod_A", PlanId = "price_M", OfferId = null }` |
| S3 | Given Stripe, when the admin adds a product ID that starts with `price_`, then the form refuses it: "This is a price ID. Enter the product ID (prod_…) and put the price ID in Price ID." |
| S4 | Given Stripe, when an add has an offer ID (for example from a form switched from Google Play), then the form refuses it (Stripe has no offers; the row would never match) |
| S5 | Given an existing Stripe row with a `price_…` product ID, when the admin changes its display name or entitlements or removes it, then the save works (the S3 rule applies to an add only) |
| S6 | Given a user with a Stripe subscription (`sub_…`) and a Stripe one-time purchase (`pi_…`), then the purchases card shows both rows: store, kind, `prod_… / price_…`, state, the full store key |
| S7 | Given the same catalog mapping, when a Stripe grant and an App Store grant are active, then "Access now" shows the entitlement with the same rules (`GrantsAccess`); a refunded Stripe one-time purchase gives no access |

## Implementation plan

**Approach.** No new package dependency. StoreBilling core already has `Store.Stripe`, and the
catalog and the grants are store-neutral: `StoreBilling.Stripe` maps `price.product` to
`LineItem.ProductId`, `price.id` to `LineItem.PlanId`, and `OfferId` is always null. The module
only needs Stripe labels and two input checks in the catalog form, and tests that pin the Stripe
rows of the user tab. Access rules come from the SDK (`GrantsAccess`, `GetAccessAsync`) for all
three stores; the module adds no store-specific access code.

**Files.**

- `src/AdminKit.StoreBilling/CatalogChange.cs` — changed: `CatalogChanges.Check` adds two rules
  for `Store.Stripe` and `CatalogChangeOp.Add` only: a product ID that starts with `price_`
  (ordinal) → `CatalogInputError.StripePriceAsProduct` (new internal member); an offer ID that is
  not empty → `CatalogInputError.OfferId`.
- `src/AdminKit.StoreBilling/Pages/CatalogEditForm.razor` — changed: for Stripe, store-specific
  labels and helper text, the offer field is hidden, and a switch to Stripe clears `OfferId`.
  Markup changes stay inside the product block of `EditPanel` (lines 56 to 68).
- `src/AdminKit.StoreBilling/Resources/BillingStrings.resx` — new keys: `BillingStripeProductId`,
  `BillingStripePriceId`, `BillingStripePriceHelp`, `BillingInvalidStripeProductId`.
- `src/AdminKit.StoreBilling/Tabs/SubscriptionsTab.razor`, `SubscriptionModels.cs` — no change
  expected. `StoreGrantRow` masks Google Play keys only; Stripe keys show in full (plan
  subscriptions.md section 10). Tests pin this.
- `tests/AdminKit.StoreBilling.Tests/BillingTestKit.cs` — fix the Stripe fixture row: now
  `ProductId = "price_basic"`, which never matches a Stripe grant. New: `prod_basic` /
  `price_basic_monthly`. Update the assertions in `CatalogPageTests` and `CatalogChangeTests`.
- Docs: `docs/store-billing.md` (Stripe catalog mapping; remove "Stripe-only views" from "Not in
  this version"), `docs/plans/subscriptions.md` line 39 (scope of #13 as here), `CHANGELOG.md`
  (`[Unreleased]` / Added).

**Contracts.** No public API change: all changed types are internal; `PublicAPI.Unshipped.txt`
does not change. The audit JSON of a catalog change keeps its shape (`store`, `productId`,
`planId`, `offerId`).

**Dependencies and version.** `StoreBilling.Entitlements` stays `[0.2.0, 0.3.0)`; no reference
to `StoreBilling.Stripe` (ADR-0008: no store SDK in the module). AdminKit release: a minor
feature without an API change; the maintainer picks 0.2.x or 0.3.0 at the tag.

**Data.** None. The catalog store and the grants are not changed. Existing Stripe rows stay valid
and editable (S5).

**Tests.** S1, S4 → `CatalogEditPageTests` (bUnit). S2 to S5 → `CatalogChangeTests`,
`CatalogSaveTests`. S6 → `SubscriptionsTabTests` (two Stripe rows, full key, no mask text).
S7 → `SubscriptionServiceTests` (Stripe subscription, Stripe purchase `Purchased` and
`Refunded`, App Store subscription, one catalog). No new integration test: the EF store is
store-neutral and is already covered.

**Risks and open questions.**

- R1. Conflict with general#26 (shell design, branch `feat/shell-design`). Now #26 changes
  `src/AdminKit/**` only. A conflict is possible in `CatalogEditForm.razor` (if #26 restyles the
  module pages), and is certain but trivial in `CHANGELOG.md` `[Unreleased]`. #13 adds no CSS and
  does not change `adminkit.css`, `AdminPage.razor` or the `src/AdminKit` resources.
- R2. Stripe allows custom product IDs (not `prod_…`). The S3 rule refuses only the `price_`
  prefix, not every ID without `prod_`.
- Q1. store-billing-dotnet #51 to #53 (revoke by subject, observed products, counts): #13 needs
  none of them and can ship first. Default: ship #13 first.
- Q2. Links to the Stripe Dashboard for `sub_…` / `pi_…` keys (with `/test/` for sandbox rows)?
  Default: no; the issue does not ask for them, and support can copy the full key.
- Q3. Customer and invoice views (subscriptions.md line 39): they need a Stripe secret key in the
  admin and `StoreBilling.Stripe`. Default: not planned; remove them from the #13 scope.
