# Changelog

All notable changes are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Solution `AdminKit.slnx`: the `AdminKit` Razor Class Library (`net10.0`), unit tests (xUnit,
  bUnit), integration tests (`WebApplicationFactory`, Testcontainers PostgreSQL) and a sample host.
- Build rules: nullable, warnings as errors, `latest-recommended` analyzers, all security rules as
  errors, NuGetAudit, deterministic build, Source Link, package validation, public API tracking
  with `Microsoft.CodeAnalysis.PublicApiAnalyzers`.
- CI: `lint`, `test`, `content-check` and `security` (gitleaks and vulnerable packages).
- Release workflow: a `v*` tag on `main` runs the checks and tests, then publishes to nuget.org
  with trusted publishing after the approval of the `nuget` environment.
- Local gate `scripts/check.sh` and `docker-compose.yml` with PostgreSQL.
- `AdminKitVersion`: a placeholder component that shows the package version.
- Architecture document (`docs/architecture.md`) and ADRs 0001–0010.

[Unreleased]: https://github.com/YuraBerez/admin-kit-dotnet/commits/main
