# ADR-0009: Public API tracking and versioning

Status: ACCEPTED
Date: 2026-12-04

## Context

An open-source package must not break its users by accident. AdminKit has three kinds of
contract: the .NET API, the database schema and the UI.

## Decision

- `Microsoft.CodeAnalysis.PublicApiAnalyzers` with `PublicAPI.Shipped.txt` and
  `PublicAPI.Unshipped.txt` in every package. A change to the public API fails the build until
  the files change.
- SemVer. All packages have the same version. Before 1.0, a minor version may break the API;
  every break is in `CHANGELOG.md`.
- Public API: abstractions, options, `AddAdminKit`, `MapAdminKit`, wrapper components and their
  parameters, permission names. Not public API: markup, CSS, page layout, MudBlazor types.
- Database: forward-only migrations. A schema change ships in a minor or major version, never in
  a patch.

## Consequences

- Every public API change is visible in the pull request diff.
- Releases move unshipped entries to shipped.
- Hosts must not depend on the admin's markup or tables.
