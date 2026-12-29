# 0008. Dependency policy

- Status: ACCEPTED
- Date: 2026-12-04

## Context

Every dependency of AdminKit becomes a dependency of the host and can cause version conflicts
with the host's own packages.

## Options

1. **Free choice per feature.** Fast to write, but the host inherits every package and its
   transitive tree.
2. **No dependencies at all.** Every grid, dialog, EF Core mapping and QR encoder written here.
3. **A short allowlist per package**, with an ADR for each new entry.

## Decision

Option 3:

- `AdminKit.Abstractions`: framework reference `Microsoft.AspNetCore.App` only. No package
  dependencies.
- `AdminKit`: `AdminKit.Abstractions`, `MudBlazor` (ADR-0002),
  `Microsoft.EntityFrameworkCore.Relational` (EF Core, ADR-0003; the database driver is in a provider
  package since ADR-0012) and one QR code encoder (see below). TOTP, password hashing and lockout come from the shared framework (Identity core). The
  opt-in Data Protection key store is an own `IXmlRepository`, not the
  `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` package. No other direct dependency.
- **QR code encoder** (for TOTP enrollment). Criteria: permissive license (MIT or Apache-2.0); no
  package dependencies; no image or graphics library (no `System.Drawing`, SkiaSharp or
  ImageSharp); output as SVG or a module matrix that AdminKit renders as SVG; maintained, with a
  release in the last 12 months. The package is `Net.Codecrete.QrCodeGenerator` **3.2.1** (MIT,
  no package dependencies, SVG output and a module matrix, release 2026-09-07). The version is
  pinned; an update is a reviewed change. `QRCoder` fails the criteria (it depends on
  `System.Drawing.Common` for `net6.0`). The admin authentication feature adds the reference
  with the MFA enrollment page.
- `AdminKit.Identity`: `AdminKit`, and through it `AdminKit.Abstractions` and EF Core (amended
  2026-12-05, see below). Identity is in the shared framework.
- `AdminKit.StoreBilling`: `AdminKit`, the `StoreBilling` core package and
  `StoreBilling.Entitlements`, version range `[1.1.0, 2.0.0)` (amended 2026-12-05, 2026-12-06, 2026-12-11 and 2026-12-13, see below).
  The host adds the store packages it uses (App Store, Google Play, Stripe). AdminKit does not
  reference a store SDK or Stripe.net.
- Not used: mediator libraries, object mappers, validation libraries, `Newtonsoft.Json`. JSON uses
  `System.Text.Json`.
- A new dependency needs an ADR. NuGetAudit and the CI vulnerable-package check cover transitive
  packages.

## Consequences

- Host libraries can reference the abstractions without MudBlazor or EF Core.
- AdminKit pins the major versions of EF Core, Npgsql and MudBlazor for the host.
- The QR code adds one small package with no transitive dependencies and no native code.

## Amendment (2026-12-05, #9)

`AdminKit.Identity` references `AdminKit`, not only `AdminKit.Abstractions`
([identity.md](../plans/identity.md), Q1). Its registration is an extension method on
`AdminKitBuilder`, and `AddUserStore` is in `AdminKit`; the async `Count` and `ToList` on
`UserManager.Users` need EF Core, which comes with `AdminKit` (ADR-0003). A host that uses
`AdminKit.Identity` always references `AdminKit`, so the reference adds no package to the host.
The package adds no NuGet package of its own: `UserManager<TUser>`, `IdentityUser<TKey>` and the
token providers are in the shared framework `Microsoft.AspNetCore.App`. The EF Core Identity
store (`Microsoft.AspNetCore.Identity.EntityFrameworkCore`) is a test-only reference.

## Amendment (2026-12-06)

The range is now `[0.2.0, 0.4.0)`. StoreBilling 0.3.0 only adds members; its one new abstract
member is on `IEntitlementService`, which `AdminKit.StoreBilling` does not implement, and the
old `RevokeGrantAsync(Guid, ...)` overload stays. The unit tests restore the lowest version
(0.2.0) and the test host uses 0.3.0, so CI runs both ends of the range.

## Amendment (2026-12-13)

The range is now `[1.1.0, 2.0.0)`. The subscription widgets need `ISubscriptionStatisticsQueries`, which
StoreBilling 1.1.0 adds. This is a deliberate manual change: Dependabot ignores the package, and a host on
StoreBilling 0.3.x or 1.0.x must upgrade StoreBilling before it upgrades AdminKit.StoreBilling. The unit
tests restore the lowest version (1.1.0) and the test host uses 1.1.0.

## Amendment (2026-12-11, #102)

The range is now `[0.3.0, 2.0.0)`. StoreBilling 1.0.0 did not change the `StoreBilling.Entitlements`
API that `AdminKit.StoreBilling` uses, so a host on StoreBilling 1.x must not get NU1608. The unit
tests restore the lowest version (0.3.0) and the test host uses 1.0.0, so CI runs both ends of the
range. Version 0.2.0 is no longer in the range.

## Amendment (2026-12-05, #12)

`AdminKit.StoreBilling` references `StoreBilling.Entitlements` with the version range
`[0.2.0, 0.3.0)` ([subscriptions.md](../plans/subscriptions.md), section 2). The package brings
the `StoreBilling` core package, so the project file has one `PackageReference`. The SDK is 0.x,
so a minor version can break its API: a new SDK minor version is a reviewed AdminKit change, not
an automatic update. Both SDK packages target `net8.0;net10.0`; their `Microsoft.Extensions.*` 8.x
references unify with the shared framework of `net10.0`. The EF Core store
(`StoreBilling.Entitlements.EntityFrameworkCore`) is a test-only reference when a test needs it.

## Amendment (2026-12-10, #86)

[ADR-0012](0012-database-provider-packages.md): `AdminKit` no longer references
`Npgsql.EntityFrameworkCore.PostgreSQL`. It references `Microsoft.EntityFrameworkCore.Relational`
(major 10), which the Npgsql provider brought before. Three new packages each reference the core
with an exact version and one EF Core provider of major 10:

- `AdminKit.PostgreSql`: `Npgsql.EntityFrameworkCore.PostgreSQL` (as before, now here).
- `AdminKit.SqlServer`: `Microsoft.EntityFrameworkCore.SqlServer` (brings `Microsoft.Data.SqlClient`).
- `AdminKit.Sqlite`: `Microsoft.EntityFrameworkCore.Sqlite` (brings `Microsoft.Data.Sqlite` and the
  bundled native SQLite library).

A host gets the driver of its own database only. AdminKit pins the major version of EF Core and of
the provider that the host selects.

## Amendment (2026-12-10, #88)

[ADR-0013](0013-files-module.md): `AdminKit.Files.AzureBlob` references `Azure.Storage.Blobs`
**12.30.2** (MIT) and `AdminKit.Files` of the same version (exact, as the provider packages do).
`AdminKit.Files` itself adds no package. Checks against the criteria above:

- Licence: MIT for `Azure.Storage.Blobs` and for the packages it brings: `Azure.Core`,
  `Azure.Storage.Common`, `System.ClientModel`, `System.IO.Hashing`, `System.Memory.Data` and
  `Microsoft.Bcl.AsyncInterfaces`. No native code, no graphics library.
- Maintained: a Microsoft package with releases every few weeks (12.30.2 is the current release).
- Version rule: the project references the lowest version that the tests run on. NuGet resolves the
  lowest applicable version, so a host gets 12.30.2 unless its own packages need a newer one. A new
  minor version of `Azure.Storage.Blobs` is a reviewed change; the major version is pinned to 12.
- NuGetAudit and the CI vulnerable-package check cover the whole tree.
- `Testcontainers.Azurite` is a test-only reference.

### AdminKit.Files.S3

[ADR-0013](0013-files-module.md): `AdminKit.Files.S3` references `AWSSDK.S3` (Apache-2.0) with the
range `[4.0.14, 5.0.0)`. Checks: the licence is Apache-2.0; the only dependency is `AWSSDK.Core`; the
package has releases in the last month. The lower bound is the first version of 4.0 whose
`AWSSDK.Core` is not affected by advisory GHSA-9cvc-h2w8-phrp (Core before 4.0.3.3), so the
restore with NuGetAudit passes at the lowest version. The tests restore the lowest version of the
range; the store contract tests also ran on the newest 4.x release. The 4.x major version is
pinned; a new major version is a reviewed change. `Testcontainers.Minio` is test-only.

## Amendment (2026-12-29, major-version bounds)

Every dependency that a host can also reference has a range bounded by the major version
(ADR-0020): `MudBlazor` `[9.17.0, 10.0.0)`, the EF Core packages `[10.0.16, 11.0.0)`,
`Npgsql.EntityFrameworkCore.PostgreSQL` `[10.0.4, 11.0.0)` and `Azure.Storage.Blobs`
`[12.30.2, 13.0.0)`. `Npgsql` and `Microsoft.Data.SqlClient` have no own reference in a package;
they come through the EF Core providers and follow their ranges. Dependabot ignores each ranged
package, so the weekly group cannot raise a floor. CI restores the lowest and the newest
supported MudBlazor and runs the tests on both. The floor moves by hand, with the steps in
ADR-0020.

## Amendment (2026-12-29, MCP SDK)

[ADR-0024](0024-mcp-server-package.md): `AdminKit.Mcp` references `ModelContextProtocol.AspNetCore`
with the range `[2.4.1, 3.0.0)`. It brings `ModelContextProtocol`, `ModelContextProtocol.Core` and
`Microsoft.Extensions.AI.Abstractions`. Checks: the licence is Apache-2.0 (SDK) and MIT
(`Microsoft.Extensions.*`); no native code; maintained. The floor 2.4.1 is the newest release whose
`net10.0` dependencies are on major 10, and it is above the patched 2.3.1 of GHSA-x863-g495-4cjc. The
range is not capped at a minor (reason in ADR-0024, "Dependency"). Dependabot ignores
`ModelContextProtocol*`. CI restores and tests 2.4.1 and the newest 2.x with warnings as errors
(NU1605, NU1608), and a pack guard checks the range in the package. No other package of AdminKit
references the SDK.
