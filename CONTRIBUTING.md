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
   the unit tests, the integration tests (PostgreSQL in Docker through Testcontainers) and pack.
   Use `scripts/check.sh --verbose` to see the full output.

5. Open a pull request into `main`. Pull requests are merged with squash or rebase.

## Local PostgreSQL

`docker compose up -d` starts PostgreSQL on port 5432 (set `ADMINKIT_PG_PORT` for another
port). The sample host reads the connection string `AdminKit` from
`samples/AdminKit.Sample/appsettings.Development.json`. The credentials are for local
development only.

```bash
dotnet run --project samples/AdminKit.Sample
```

## Migrations

AdminKit owns its migrations in `src/AdminKit/Data/Migrations`. `tools/AdminKit.DesignHost` is the
startup project of the EF Core tools; it holds the design-time context factory.

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/AdminKit \
  --startup-project tools/AdminKit.DesignHost --output-dir Data/Migrations
```

Then:

1. In `<timestamp>_<Name>.cs`, change `public partial class <Name>` to `internal partial class`.
   Migrations are not public API.
2. Run `dotnet format AdminKit.slnx` (file-scoped namespace, no byte order mark).
3. A shipped migration never changes. Before the first release (0.1.0), the unreleased migrations
   are combined into one `InitialCreate`.

The unit tests fail when the model has changes without a migration, or when a migration is
public.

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
