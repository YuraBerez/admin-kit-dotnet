# AGENTS.md — rules for AI coding agents

This file is the single source of truth for AI assistants that work in this repository.
`CLAUDE.md` imports it.

## Project

AdminKit is a standalone, open-source admin panel for ASP.NET Core backends, shipped as a Blazor
Razor Class Library on NuGet. A host adds it with `AddAdminKit` and `MapAdminKit`. It targets
`net10.0` only and supports PostgreSQL, SQL Server and SQLite through one provider package each
(ADR-0012). It has no dependency on, and no knowledge of, any application that uses it.

Architecture and decisions: [docs/](docs/README.md).

## Hard rules

- **No external project references.** Code, comments, docs, samples, test fixtures, commit
  messages, pull request and issue text, and package metadata must not mention any application,
  company project, private repository, internal ticket, cloud resource name or business detail.
  Use neutral placeholders (`example.com`, `Customer`, `Order`). CI rejects forbidden content.
- **Commit identity.** Every commit uses the maintainer's configured `user.name` and
  `user.email` (no `user@host.local` address made from the machine name). No commit or pull
  request names an AI assistant as a co-author (`Co-Authored-By: Claude ...`) or adds a
  "Generated with" line. CI (`scripts/check-commits.sh`) rejects both.
- **No secrets.** Never commit keys, tokens, real connection strings or real user data. The only
  credentials in the repo are the local development ones in `docker-compose.yml` and the sample's
  `appsettings.Development.json`. Generate synthetic test data in the tests.
- **Public API is a contract.** Every public member has XML docs and a line in
  `PublicAPI.Unshipped.txt`. Breaking changes go in `CHANGELOG.md` and follow SemVer. Keep types
  `internal` unless a host must use them.
- **Security rules are never suppressed.** `AnalysisModeSecurity=All` makes every security rule a
  build error. Fix the code; do not add a `#pragma`, `[SuppressMessage]` or `.editorconfig`
  severity change for a security rule. Do not suppress other analyzer rules to make the build
  pass either; the one exception is RS0041 in the Razor projects (ADR-0010).
- **Public `.razor` components are allowed** ([ADR-0010](docs/adr/0010-razor-components-public-api.md)).
  The Razor projects (`src/AdminKit`, `src/AdminKit.StoreBilling`, `src/AdminKit.Files`,
  `src/AdminKit.FeatureFlags`, `src/AdminKit.Quiz`, `src/AdminKit.Challenges`, `src/AdminKit.Mcp`) set
  `<NoWarn>$(NoWarn);RS0041</NoWarn>` in their own project files, because the generated
  `BuildRenderTree` is nullable-oblivious. No other project and no other rule is suppressed:
  RS0016 and RS0017 stay on, and the `PublicAPI` files keep the generated
  `~override ...BuildRenderTree` lines. Do not add `_Imports.razor` (its generated type is
  public). Start every `.razor` file with its own `@using` lines: C# global usings do not make a
  component tag such as `<MudTable>` resolve (RZ10012).

## Workflow

1. Branch from `main`; open a pull request into `main`.
2. Write tests first for new behavior. Cover the happy path, errors and edge cases. Components
   get bUnit tests; database and HTTP behavior gets integration tests.
3. Run the local gate before you push. It must print `✔ check passed`:

   ```bash
   scripts/check.sh            # quiet; a failed step prints the tail of its log
   scripts/check.sh --verbose  # full output
   ```

   Docker must run (the integration tests start PostgreSQL and SQL Server with Testcontainers;
   `ADMINKIT_TEST_MSSQL_IMAGE` changes the SQL Server image). Set
   `FORBIDDEN_PATTERNS` to also run the content check.
4. Add a `CHANGELOG.md` entry under `[Unreleased]`.

## Layout

```text
src/AdminKit/                    the package (Razor Class Library); no database driver
src/AdminKit.PostgreSql/         PostgreSQL dialect and migrations (package)
src/AdminKit.SqlServer/          SQL Server and Azure SQL Database dialect and migrations (package)
src/AdminKit.Sqlite/             SQLite dialect and migrations (package)
src/AdminKit.Abstractions/       contracts for host libraries (shared framework only)
src/AdminKit.Identity/           ASP.NET Core Identity user store adapter (package)
src/AdminKit.StoreBilling/       subscriptions module over StoreBilling.Entitlements (package)
src/AdminKit.FeatureFlags/       feature flags and remote config module (package)
src/AdminKit.Quiz/               quiz module: steps, publish snapshots, answer sessions (package)
src/AdminKit.Challenges/         challenges module: programs of days, localizable texts, publish snapshots (package)
src/AdminKit.Mcp/                MCP server: module, options, endpoint with its own bearer scheme, isolation from a host MCP server (package)
tools/AdminKit.DesignHost/       startup project for `dotnet ef`; not packed
tests/AdminKit.Tests/            unit and component tests (xUnit, bUnit)
tests/AdminKit.TestHost/         host for the integration tests (setting `Scenario`); not packed
tests/AdminKit.IntegrationTests/ host tests (WebApplicationFactory + Testcontainers PostgreSQL)
tests/AdminKit.Database.Shared/  provider-neutral database suites (source only, linked into the three projects)
tests/AdminKit.SqlServer.IntegrationTests/ the suites and the rights tests on SQL Server (Testcontainers)
tests/AdminKit.Sqlite.IntegrationTests/    the suites on SQLite (temporary files)
tests/AdminKit.Identity.Tests/   Identity store tests (Testcontainers PostgreSQL)
tests/AdminKit.PackageTests/     host built from the packed .nupkg, not a project reference (Docker)
tests/AdminKit.StoreBilling.Tests/ subscriptions module unit and component tests (xUnit, bUnit)
tests/AdminKit.FeatureFlags.Tests/ feature flags unit and component tests (the database suite is in AdminKit.Database.Shared)
tests/AdminKit.Quiz.Tests/       quiz unit tests (the database suite is in AdminKit.Database.Shared)
tests/AdminKit.Challenges.Tests/ challenges unit and component tests (the database suite is in AdminKit.Database.Shared)
tests/AdminKit.Mcp.Tests/        MCP unit tests and in-process hosts on SQLite files (no Docker; CI runs them on the lowest and the newest SDK 2.x)
tests/AdminKit.Mcp.IntegrationTests/ the MCP threat-model suite (ADR-0024): Kestrel hosts, real tokens, PostgreSQL and SQL Server (Testcontainers; CI runs it on both SDK legs)
samples/AdminKit.Sample/         minimal host; not packed
docs/                            architecture, ADRs (docs/adr/)
scripts/check.sh                 the full local gate
scripts/add-migration.sh         adds a migration for each database provider
scripts/check-content.sh         forbidden-content check used by CI
scripts/check-coverage.sh       coverage gate: minimum and baseline (.quality/coverage-baseline)
scripts/test-retry.sh            runs dotnet test, re-runs failed tests once (flaky-test policy)
docker-compose.yml               local PostgreSQL for the sample host
```

Migrations: see `CONTRIBUTING.md` (one migration for each provider; generated migration classes
are made `internal`).

Only the projects under `src/` are packed. `Directory.Build.props` gives them the package
metadata, XML docs and the public API analyzers.

## CI

`.github/workflows/ci.yml` runs on GitHub-hosted Linux runners: `lint` (build with warnings as
errors, `dotnet format`, pack with package validation), `test` (unit and integration tests with
coverage; a minimum of 90 % and a 0.5 pp regression check against `.quality/coverage-baseline`, see [CONTRIBUTING](CONTRIBUTING.md#coverage)), `content-check` and `security` (gitleaks secret scan and vulnerable NuGet packages).
All four are required on `main`. Tests run through `scripts/test-retry.sh`: a failed test is re-run once, and a test that passes on the re-run is reported as flaky (job summary), not failed ([CONTRIBUTING](CONTRIBUTING.md#flaky-tests)). A `v*` tag runs `release.yml`, which publishes to NuGet; only a
maintainer tags. All actions are pinned to a commit SHA.

## Security checks

- Build: `AnalysisModeSecurity=All` turns every .NET security rule into a build error; NuGetAudit
  fails restore on a known-vulnerable package (direct or transitive).
- CI `security` job: gitleaks scans the history and the pull request for secrets; the
  vulnerable-package check runs `dotnet list package --vulnerable --include-transitive`.
- GitHub: secret scanning with push protection, CodeQL code scanning (default setup, repository
  settings), Dependabot alerts and security updates.
