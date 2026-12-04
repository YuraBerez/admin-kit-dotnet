# ADR-0008: Dependency policy

Status: ACCEPTED
Date: 2026-12-04

## Context

Every dependency of AdminKit becomes a dependency of the host and can cause version conflicts
with the host's own packages.

## Decision

- `AdminKit.Abstractions`: framework reference `Microsoft.AspNetCore.App` only. No package
  dependencies.
- `AdminKit`: `AdminKit.Abstractions`, `MudBlazor` (ADR-0002) and
  `Npgsql.EntityFrameworkCore.PostgreSQL` (brings EF Core, ADR-0003). TOTP, password hashing and
  lockout come from the shared framework (Identity core). No other direct dependency.
- `AdminKit.Identity`: `AdminKit.Abstractions` only. Identity is in the shared framework.
- `AdminKit.StoreBilling`: `AdminKit` and the `StoreBilling` core package. The host adds the store
  packages it uses (App Store, Google Play, Stripe). AdminKit does not reference a store SDK or
  Stripe.net.
- Not used: mediator libraries, object mappers, validation libraries, `Newtonsoft.Json`. JSON uses
  `System.Text.Json`.
- A new dependency needs an ADR. NuGetAudit and the CI vulnerable-package check cover transitive
  packages.

## Consequences

- Host libraries and `AdminKit.Identity` can reference the abstractions without MudBlazor or
  EF Core.
- AdminKit pins the major versions of EF Core, Npgsql and MudBlazor for the host.
- Some small features (for example a QR code for TOTP enrollment) need own code or a new ADR.
