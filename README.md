# AdminKit

An embeddable admin panel for ASP.NET Core backends. AdminKit is a Blazor Razor Class Library
that you add to your own host with a NuGet package: the admin runs inside your backend, on your
PostgreSQL database, behind its own authentication.

> **Status: pre-release.** The packages 0.1.0 and 0.2.0 are on [nuget.org](https://www.nuget.org/packages/AdminKit).
> The API is not stable yet (0.x versions can have breaking changes). Check the
> [CHANGELOG](CHANGELOG.md) before you update.

## Planned features (v0.1)

- Two calls in the host: `services.AddAdminKit(...)` and `app.MapAdminKit("/admin")`.
- Admin shell: layout, navigation from the registered modules, dashboard.
- Own admin database tables in a separate schema of the host's PostgreSQL database, with
  migrations.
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
| `AdminKit` | The host: `AddAdminKit`, `MapAdminKit`, the admin UI and database |
| `AdminKit.Abstractions` | Host libraries and modules: contracts only, no package dependencies |
| `AdminKit.Identity` | Hosts with app users in ASP.NET Core Identity: a ready user store |
| `AdminKit.StoreBilling` | Subscriptions module (v0.2): admin UI over StoreBilling.Entitlements. Guide: [docs/store-billing.md](docs/store-billing.md) |
| `AdminKit.Files` | Files module: upload static files, copy a permanent public URL. Local store; no database. Guide: [docs/files.md](docs/files.md) |

## Requirements

- .NET 10
- PostgreSQL 16 or later (the tests run on PostgreSQL 18)

## Documentation

Start with the [getting-started guide](docs/getting-started.md). All documents: [docs/](docs/README.md).

## Development

```bash
docker compose up -d        # local PostgreSQL for the sample host
scripts/check.sh            # the full local gate (the same steps as CI)
```

The integration tests start their own PostgreSQL container, so Docker must run. See
[CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE)
