# AdminKit

An embeddable admin panel for ASP.NET Core backends. AdminKit is a Blazor Razor Class Library
that you add to your own host with a NuGet package: the admin runs inside your backend, on your
PostgreSQL, SQL Server or SQLite database, behind its own authentication.

> **Status: stable.** The current version is 1.0.0, on [nuget.org](https://www.nuget.org/packages/AdminKit).
> From 1.0.0 the 1.x compatibility policy applies ([ADR-0020](docs/adr/0020-1x-compatibility-policy.md)):
> a minor or patch update needs no code change. Check the [CHANGELOG](CHANGELOG.md) before you update.

## Planned features (v0.1)

- Two calls in the host: `services.AddAdminKit(...)` and `app.MapAdminKit("/admin")`.
- Admin shell: layout, navigation from the registered modules, dashboard.
- Own admin database tables in a separate schema of the host's database (PostgreSQL, SQL Server
  or SQLite), with migrations for each database.
- Admin authentication: login, MFA, lockout, first super admin. Admins are separate from the
  users of your application.
- Permission-based roles: built-in and custom roles.
- Audit log of admin actions.
- Module API (`IAdminModule`) to add pages, navigation and permissions.
- Users module: manage one or more user types of your application through `IAdminUserStore`.
- ASP.NET Core Identity adapter (`AdminKit.Identity`): user types over `UserManager<TUser>` with
  profile edit, change email, password reset and block ([guide](docs/identity.md)).

## Packages

| Package | For |
|---|---|
| `AdminKit` | The host: `AddAdminKit`, `MapAdminKit`, the admin UI. No database driver: add one provider package |
| `AdminKit.PostgreSql` | The database: PostgreSQL 16 or later (`o.UsePostgreSql(...)`) |
| `AdminKit.SqlServer` | The database: SQL Server 2019 or later, Azure SQL Database (`o.UseSqlServer(...)`) |
| `AdminKit.Sqlite` | The database: SQLite, for small or local hosts (`o.UseSqlite(...)`) |
| `AdminKit.Abstractions` | Host libraries and modules: contracts only, no package dependencies |
| `AdminKit.Identity` | Hosts with app users in ASP.NET Core Identity: a ready user store |
| `AdminKit.StoreBilling` | Subscriptions module (v0.2): admin UI over StoreBilling.Entitlements. Guide: [docs/store-billing.md](docs/store-billing.md) |
| `AdminKit.Files` | Files module: upload static files, copy a permanent public URL. Local store; no database. Guide: [docs/files.md](docs/files.md) |
| `AdminKit.Files.AzureBlob` | Azure Blob Storage store for the Files module ([guide](docs/files.md#azure-blob-storage)) |
| `AdminKit.Files.S3` | Files store on AWS S3, Cloudflare R2 or MinIO (`UseS3`). Guide: [docs/files.md](docs/files.md#s3-cloudflare-r2-and-minio) |
| `AdminKit.FeatureFlags` | Feature flags and remote config: the host declares keys in code, admins change them on a page, every process applies the change with no restart. Typed values, dynamic keys, live options, a client endpoint. Guide: [docs/feature-flags.md](docs/feature-flags.md) |
| `AdminKit.Quiz` | Quiz builder: ordered steps (info, single choice, multiple choice, slider), a draft and publish lifecycle with immutable snapshots, a delivery endpoint and anonymous answer sessions. Guide: [docs/quiz.md](docs/quiz.md) |
| `AdminKit.Challenges` | Challenges builder: programs of days (lesson, micro action, cheer, optional art key) with texts per locale, a draft and publish lifecycle with immutable snapshots and a published read model for the host. Guide: [docs/challenges.md](docs/challenges.md) |
| `AdminKit.Mcp` | MCP server: an AI agent reads and changes admin data through the admin services, on its own endpoint in the admin branch with its own bearer scheme and opt-ins for each entity; read-only tokens by default, read tools for every entity, write tools only for the opt-ins. Guide: [docs/mcp.md](docs/mcp.md) |

## Agent skills

Two [Agent Skills](https://agentskills.io) for `AdminKit.Mcp` are in [`skills/`](skills):

- [`adminkit-mcp`](skills/adminkit-mcp/SKILL.md): for AI agents that use the admin MCP server (call order,
  previews and confirmed writes, errors, safety rules).
- [`adminkit-mcp-host`](skills/adminkit-mcp-host/SKILL.md): for developers who add the server to a host,
  issue a token and connect Claude Code, Claude Desktop or another client.

See [docs/mcp.md](docs/mcp.md#agent-skills).

## Requirements

- .NET 10
- One database: PostgreSQL 16 or later (the tests run on PostgreSQL 18), SQL Server 2019 or later
  or Azure SQL Database (compatibility level 130 or higher), or SQLite 3.38 or later (the bundled
  library is newer)

## Databases

Add `AdminKit` and one provider package, and select the database in the options. The provider
packages have the same version as `AdminKit`.

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString));      // AdminKit.PostgreSql
builder.Services.AddAdminKit(o => o.UseSqlServer(connectionString));   // AdminKit.SqlServer
builder.Services.AddAdminKit(o => o.UseSqlite("Data Source=app.db"));  // AdminKit.Sqlite
```

Each provider package has its own migrations; `admin-kit migrate` and `ApplyMigrationsOnStart`
apply them. The behaviour is the same on the three databases, with these exceptions:

| Topic | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| Audit log immutability | triggers; a separate runtime role cannot switch them off | triggers and `DENY`; a separate runtime user without `ALTER` cannot switch them off | triggers stop bugs only; SQLite has no roles, so a process that can write the file can change the log |
| Parallel admins | row locks | row locks (`UPDLOCK`) | one writer at a time; others wait up to 30 seconds |
| Several servers | yes | yes | no: one machine, a local file system (WAL mode recommended) |
| Database roles, `--grant-to` | yes | yes (database users) | no |
| Entity search on a host context | case-insensitive (`ILIKE`) | the collation of the column (usually case-insensitive) | case-insensitive for ASCII only |
| Key strings (settings, permissions, audit values) | case-sensitive | case-sensitive (binary collation); trailing spaces are not significant | case-sensitive |
| Table names | `admin.<table>` | `admin.<table>` | `admin_<table>` (SQLite has no schemas) |
| Times | `timestamptz` | `datetimeoffset(6)` | `INTEGER`, UTC microseconds since 1970 |

### Upgrade from 0.5

0.6.0 adds the dashboard widgets, the personal dashboard layout and the UI kit. Update all packages to 0.6.0
and apply the migrations (the new table is `dashboard_layout`). Breaking items: a new member of
`IAdminModuleBuilder` (test doubles), the reserved module ID `system`, `StoreBilling.Entitlements` 1.1.0 or
later for `AdminKit.StoreBilling`, and a `DateTimeOffset` value converter on SQLite for the user widgets. The
full list and the steps are in the [CHANGELOG](CHANGELOG.md#060---2026-12-14).

### Upgrade from 0.4 (PostgreSQL)

0.5.0 moves the PostgreSQL support into its own package and adds the table `feature_flag_overrides`.
The package move is a breaking change:

1. Add the package `AdminKit.PostgreSql` with the same version as `AdminKit`.
2. Build. `o.UseNpgsql(connectionString)` compiles without a change: it is now an extension method
   of the new package, in the namespace of `AddAdminKit`. (2.0 renames it to `UsePostgreSql`; see
   [Upgrade to 2.0](docs/upgrade-2.0.md).)
3. Run the migrations before or at the deploy (`admin-kit migrate`, or the migrate step of your host).
   0.5.0 adds the table `feature_flag_overrides` to every provider. The switch to the provider
   package changes no migration ID, history table or schema, but this new table must be created.
   A host that grants the runtime role by hand must grant the new table (`admin-kit migrate
   --grant-to` does it).

A library that was compiled against 0.4 and calls `UseNpgsql` must be compiled again.

## Documentation

Start with the [getting-started guide](docs/getting-started.md). Upgrade from 0.x: [upgrade guide](docs/upgrade-to-1.0.md). Upgrade from 1.x to 2.0 (in preparation): [upgrade guide](docs/upgrade-2.0.md). See a filled admin: [demo host](docs/demo.md). The dashboard and its widgets: [docs/dashboard.md](docs/dashboard.md). Shared UI for module pages (buttons, forms, data table): [docs/ui-kit.md](docs/ui-kit.md). What 1.x promises (API, schema, dependencies, deprecation, reserved IDs): [ADR-0020](docs/adr/0020-1x-compatibility-policy.md). All documents: [docs/](docs/README.md).

## Development

```bash
docker compose up -d        # local PostgreSQL for the sample host
scripts/check.sh            # the full local gate (the same steps as CI)
```

The integration tests start their own PostgreSQL and SQL Server containers, so Docker must run.
See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE)
