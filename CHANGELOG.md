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
- `AdminKit.Abstractions` package: `IAdminContext`, `AdminActor`, `AdminActorKind` and
  `IAdminUnitOfWork`. It references only the ASP.NET Core shared framework.
- `services.AddAdminKit(o => ...)` with `AdminKitOptions`: `UseNpgsql`,
  `MigrationsConnectionString`, `ApplyMigrationsOnStart` and `MigrationsGrantTo`. The options are
  checked when the host starts; a second `AddAdminKit` call throws.
- Admin database: schema `admin`, history table `admin.__migrations_history`, first migration
  with table `settings`. The admin uses its own connection pool, not the host's data source.
- `IAdminUnitOfWork`: one connection and one transaction for the AdminKit contexts in a unit.
- `app.RunAdminKitCommandsAsync(args)` with `admin-kit migrate [--grant-to <role>]`, run from the
  host's own executable. Exit codes 0, 1 and 2. The role name is checked (`public` and `pg_*`
  are rejected, the role must exist) and is never part of the SQL text. Grants are serialized
  with an advisory lock, and the runtime role gets no rights on `admin.__migrations_history`.
  A grant to the migration role or to the owner of schema `admin` is rejected.
- `ApplyMigrationsOnStart`: migrations before the server accepts requests, with an optional grant
  to the runtime role (`MigrationsGrantTo`).
- The sample host calls `AddAdminKit` and `RunAdminKitCommandsAsync`.

[Unreleased]: https://github.com/YuraBerez/admin-kit-dotnet/commits/main
