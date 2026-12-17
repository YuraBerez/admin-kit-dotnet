# Contributing

Thanks for your interest in AdminKit.

1. Open an issue first for a large change, so we can agree on the approach.
2. Fork the repo and create a branch from `main`.
3. Add tests for every change in behavior.
4. Run the same checks as CI before you push:

   ```bash
   scripts/check.sh
   ```

   It runs restore, build (Release, warnings are errors), `dotnet format --verify-no-changes`,
   the unit tests, the integration tests (PostgreSQL and SQL Server in Docker through
   Testcontainers, SQLite in temporary files) and pack. The SQL Server 2019 image is linux/amd64
   only; on an arm64 computer set `ADMINKIT_TEST_MSSQL_IMAGE` (for example to a 2022 image) when
   it does not start under emulation.
   Use `scripts/check.sh --verbose` to see the full output.

5. Open a pull request into `main`. Pull requests are merged with squash or rebase.

## Flaky tests

CI runs the tests through `scripts/test-retry.sh`. A test that fails is re-run **once**, and only
the failed tests are re-run (the same arguments, so coverage is still collected, and the merged
coverage report never counts a line twice). If the test passes on the re-run, the job is green and
the test is listed as **flaky** in the job summary and in a `Flaky test` annotation. If it fails
again, the job is red. A failure that is not a failed test (build error, crashed test host) is not
re-run. A flaky test is a bug: fix it or open an issue; do not rely on the re-run. A theory
(a test with data rows) is re-run as a whole. To use the same policy on your computer:

```bash
scripts/test-retry.sh ./test-results AdminKit.slnx -c Release
```

## Coverage

CI and `scripts/check.sh` merge the line coverage of all test projects (unit and integration; a
re-run of a flaky test counts as a union, never twice) with `scripts/check-coverage.sh`. It counts
the packages under `src/`. It skips test projects, test hosts, samples, tools and the generated
migrations. The check fails when:

- the coverage is below the minimum (90 %, `MIN_COVERAGE` in the script), or
- the coverage is more than 0.5 percentage points below `.quality/coverage-baseline`
  (96.17 % when the check was added), even above the minimum.

When your change raises the coverage, raise the baseline in the same pull request: run the tests
with `--collect:"XPlat Code Coverage"` into one folder, then
`scripts/check-coverage.sh <folder> --update-baseline` and commit `.quality/coverage-baseline`.
The option only raises the number. Lowering the baseline or the minimum needs the maintainer's
agreement in the pull request.

## Local PostgreSQL

`docker compose up -d` starts PostgreSQL on port 5432 (set `ADMINKIT_PG_PORT` for another
port). The sample host reads the connection string `AdminKit` from
`samples/AdminKit.Sample/appsettings.Development.json`. The credentials are for local
development only.

```bash
dotnet run --project samples/AdminKit.Sample
```

## Migrations

Each database provider package owns its migrations (ADR-0012): `src/AdminKit.PostgreSql/Migrations`,
`src/AdminKit.SqlServer/Migrations` and `src/AdminKit.Sqlite/Migrations`. `tools/AdminKit.DesignHost`
is the startup project of the EF Core tools; its design-time factory reads the provider from the
arguments after `--`. A model change needs one migration for each provider, with the same name:

```bash
scripts/add-migration.sh <Name>
```

The script runs `dotnet ef migrations add` for the three providers, for example:

```bash
dotnet ef migrations add <Name> --project src/AdminKit.SqlServer \
  --startup-project tools/AdminKit.DesignHost --context AdminKitDbContext \
  --output-dir Migrations --namespace AdminKit.Data.Migrations -- --provider sqlserver
```

Then it makes the migration classes `internal` (migrations are not public API), moves constant
arrays and seed rows into the forms that the analyzers accept (`scripts/fix-migration.py`) and runs
`dotnet format AdminKit.slnx`. Read each new file: SQL such as the audit triggers is never
generated, and each provider has its own.

A shipped migration never changes: `ShippedMigrationsTests` pins the SHA-256 of every migration and designer file of a
release (`tests/AdminKit.Tests/Data/ShippedMigrations.sha256`). When a release ships new migrations, add their lines to
the file (`sha256sum`, line endings as LF). The unit tests fail when the model of a provider has changes
without a migration, when a migration is public, or when the PostgreSQL migrations no longer give
the script of 0.4.0 (`tests/AdminKit.Tests/Data/PostgreSqlMigrations-0.4.0.sql`; the test generates
the script only up to the last 0.4.0 migration, so a new migration does not change that file).

The upgrade test (`tests/AdminKit.Database.Shared/UpgradeSuite.cs`, on PostgreSQL, SQL Server and
SQLite) applies the migrations up to the last one of a release (0.3.0, 0.5.2), writes rows into every
table that exists there, applies the rest and reads the rows back through the current services. A
new migration needs no change in it, unless it changes an old table: then write the rows of that
table with SQL for the old columns. Add a line for each new release that ships a migration.

## Rules

- Never commit secrets, real user data or production connection strings. Test data must be
  synthetic.
- Public API members need XML documentation.
- A change to the public API fails the build (rules RS0016 and RS0017) until you add the new
  members to the `PublicAPI.Unshipped.txt` file of that project. Use the code fix "Add to the
  public API" in your IDE, or copy the symbol from the error message. A release moves the lines
  to `PublicAPI.Shipped.txt`.
- Public components can be `.razor` files. The Razor project suppresses only RS0041 (generated
  code is nullable-oblivious); RS0016 and RS0017 stay on, and the `PublicAPI` files keep the
  generated `~override ...BuildRenderTree` lines. Do not add `_Imports.razor`; start every
  `.razor` file with its own `@using` lines (C# global usings do not resolve component tags). See
  [ADR-0010](docs/adr/0010-razor-components-public-api.md).
- Follow the 1.x compatibility policy ([ADR-0020](docs/adr/0020-1x-compatibility-policy.md)): new
  capabilities are optional interfaces or default interface methods, never new required members;
  schema changes only add; a lower bound of a dependency rises only in a minor release; a member
  is `[Obsolete]` for one minor release before the next major release removes it. State the rule
  in the pull request description.
- Never suppress a security analyzer rule to make the build pass. Fix the code.
- Add a `CHANGELOG.md` entry under `[Unreleased]`.

## Releases

Only a maintainer releases.

1. A pull request moves the `PublicAPI.Unshipped.txt` lines to `PublicAPI.Shipped.txt` and
   changes `## [Unreleased]` in `CHANGELOG.md` to `## [x.y.z] - YYYY-MM-DD`.
2. After the merge, the maintainer pushes the tag `vx.y.z` on that commit of `main`.
3. `release.yml` checks the tag (on `main`, a `CHANGELOG.md` section for the version, content,
   vulnerable packages), runs the unit and integration tests, and waits for the approval of the
   `nuget` environment. Then it packs, publishes to nuget.org and makes a GitHub release with the
   `CHANGELOG.md` section as notes.

Publishing uses nuget.org trusted publishing (OIDC); the repository stores no NuGet API key. The
nuget.org policy names this repository, the workflow `release.yml` and the environment `nuget`,
and the repository variable `NUGET_USER` holds the nuget.org profile name.
