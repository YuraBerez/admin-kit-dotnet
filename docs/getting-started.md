# Getting started

This guide adds AdminKit 1.x to an ASP.NET Core host. You migrate the admin database, create the
first SuperAdmin and sign in. It takes about 10 minutes. Every code block here was built and run
against the packages 1.1.0.

Do you want to see a filled admin first? Run the [demo host](demo.md). It needs one command.

Do you upgrade from 0.x? Read the [upgrade guide](upgrade-to-1.0.md).

> **Status: stable.** AdminKit 1.0.0 is the first stable release. A minor or patch version only
> adds. The promise is in [ADR-0020](adr/0020-1x-compatibility-policy.md).

## Requirements

- .NET 10 and one database: PostgreSQL 16 or later, SQL Server 2019 or later (or Azure SQL
  Database), or SQLite for a small or local host. See [Databases](../README.md#databases) for the
  differences.
- An ASP.NET Core host. Your host does not need Blazor: AdminKit runs its own pages in its own
  pipeline branch.

## 1. Install

Start from an empty web project, or use your own host:

```bash
dotnet new web -n MyApp
cd MyApp
dotnet add package AdminKit
dotnet add package AdminKit.Sqlite       # or AdminKit.PostgreSql, or AdminKit.SqlServer
```

Use the same version for all AdminKit packages. Each database has its own package: it holds the
provider and the migrations.

| Database | Package | In `AddAdminKit` |
|---|---|---|
| PostgreSQL | `AdminKit.PostgreSql` | `o.UsePostgreSql(connectionString)` |
| SQL Server | `AdminKit.SqlServer` | `o.UseSqlServer(connectionString)` |
| SQLite | `AdminKit.Sqlite` | `o.UseSqlite(connectionString)` |

If the host project has no Razor components of its own, also set `RequiresAspNetWebAssets` in the
project file. The admin shell loads `_framework/blazor.web.js`, and the SDK adds that file to the
host only with this property. Without it, `/admin/_framework/blazor.web.js` answers 404 and the
interactive pages do not start. A package cannot set it, because the SDK reads it in the
restore. The build warns with `ADMINKIT001` when it is missing.

```xml
<PropertyGroup>
  <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
</PropertyGroup>
```

A module or a host library that only implements AdminKit contracts (modules, user stores) needs
only `AdminKit.Abstractions`. For app users in ASP.NET Core Identity, also add
`AdminKit.Identity` (see [ASP.NET Core Identity](#aspnet-core-identity)).

## 2. Register and map

Set the connection string in `appsettings.json`. For SQLite, the file is made at the first start:

```json
{
  "ConnectionStrings": {
    "AdminKit": "Data Source=app.db"
  }
}
```

For PostgreSQL, use `Host=localhost;Database=myapp;Username=...;Password=...`. Keep a real password
in user secrets or in the environment, not in this file.

Replace `Program.cs`:

```csharp
// Program.cs
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAdminKit(o =>
{
    o.UseSqlite(builder.Configuration.GetConnectionString("AdminKit")!);   // or UsePostgreSql / UseSqlServer
    o.ProductName = "My App Admin";
    o.TotpIssuer = "My App Admin";

    // Development only: migrate at start (step 3), and keep the Data Protection keys in the admin
    // schema. Production needs protected keys (see "Data Protection keys" in the security notes).
    o.ApplyMigrationsOnStart = builder.Environment.IsDevelopment();
    if (builder.Environment.IsDevelopment())
    {
        o.StoreDataProtectionKeysInAdminSchema();
    }
});

var app = builder.Build();

// Runs "dotnet MyApp.dll admin-kit <command>" and returns true; a normal start returns false.
if (await app.RunAdminKitCommandsAsync(args))
{
    return;
}

app.MapGet("/", () => "My app");
app.MapAdminKit("/admin");   // once, after your own middleware and endpoints
await app.RunAsync();
```

- `AddAdminKit` registers the services, the options and the start checks. It returns an
  `AdminKitBuilder` for modules and user stores.
- `MapAdminKit` puts the admin in its own pipeline branch under the prefix. A request under the
  prefix never reaches your middleware or endpoints. Call it once.
- The admin uses its own tables. They are in the schema `admin` (PostgreSQL, SQL Server) or have
  the prefix `admin_` (SQLite). Your own tables stay in your own schema.

### Product name and logo

The sign-in pages, the app bar and the browser tab title show the product name, "AdminKit" by
default. Set your own name and, optionally, a logo:

```csharp
builder.Services.AddAdminKit(o =>
{
    // as in step 2
    o.ProductName = "Acme Admin";
    o.LogoUrl = "/brand/logo.svg";   // a file that your app serves, or a data:image/ URL
    o.PrimaryColor = "#0F766E";      // the brand colour, #RRGGBB
});
```

The logo shows 32 pixels high, next to the name. The admin CSP loads images only from the same
origin and from `data:`, so `LogoUrl` is a root path (`/...`) or a `data:image/` URL; another value
stops the start. A relative path does not work: it resolves under the admin prefix, which serves
only the admin.

`PrimaryColor` is the brand colour of primary buttons, links, the selected menu entry and focus
rings, in the shell and on the sign-in pages. The default is indigo (`#4F46E5`). AdminKit makes
the dark-mode colour itself. When the colour has too little contrast on the page, AdminKit makes
it darker (light mode) or lighter (dark mode). A value that is not `#RRGGBB` stops the start.

The app bar and the sign-in pages have a theme switch (automatic, light, dark). Automatic, the
default, follows the system setting. The choice stays in the browser of the admin. If the browser
blocks storage (for example private mode or a sandboxed iframe), the choice does not persist: it
resets to automatic on each full page load, including after a form post or link on the sign-in pages.
Set `o.ShowThemeSwitch = false` to hide the switch; the theme then always follows the system setting.

## 3. Migrate the admin database

AdminKit owns its migrations. Run them as a separate step before the new version starts:

```bash
dotnet MyApp.dll admin-kit migrate
```

The code in step 2 migrates at start in Development, so a local run needs no extra step.

In production on PostgreSQL or SQL Server, use two database users: a migration user that owns
the schema `admin` (`o.MigrationsConnectionString`) and a runtime user with limited rights
(`admin-kit migrate --grant-to <runtime-user>`). The runtime user then cannot change or switch
off the audit triggers. See [Database roles](architecture.md#database-roles). SQLite has no
users: `--grant-to` is refused, and the audit triggers stop bugs only.

## 4. Create the first SuperAdmin

The page `/admin/setup` exists only while the database has no active SuperAdmin. It needs a
single-use token that you create on the server.

Start the host in the first terminal. The `dotnet new web` template runs in Development. The host
keeps running:

```bash
dotnet run
```

Create the token in a second terminal:

```bash
dotnet run --no-build -- admin-kit setup-token --expires 30m
```

1. The command prints the token on standard output. It never logs it.
2. Open `/admin/setup` on the URL that `dotnet run` prints, enter the token, then the email, the display name and a
   password.
3. Sign in. The first sign-in enrolls the authenticator app (TOTP) and shows the recovery codes.
   Save the codes.

You can instead run `admin-kit create-superadmin --email owner@example.com`. The command
reads the password from the environment variable `ADMINKIT_SUPERADMIN_PASSWORD` or from standard
input. It never takes the password as an argument.

When the SuperAdmin is locked out, `admin-kit unlock`, `admin-kit reset-mfa` and
`admin-kit reset-password` (all with `--email`) are the way back in. All commands:
[architecture.md](architecture.md#migrations).

## 5. Add your own data

The admin is empty until you register something. Chain the calls on the `AddAdminKit(...)` call
from step 2. Do not call `AddAdminKit` again.

```csharp
builder.Services.AddAdminKit(/* as in step 2 */)
    .AddUserStore<CustomerStore>("customer", t => t.DisplayName = "Customers")
    .AddUserStore<PartnerStore>("partner", t => t.DisplayName = "Partners");
```

An app user type is a kind of user of your application (for example `customer`). One store class
serves one type. The store reads and changes the users; AdminKit adds the list, the detail page,
the permissions and the audit. A store always implements `IAdminUserStore` (search and find). It
adds one interface for each capability it supports: `IAdminUserProfileStore` (edit),
`IAdminUserEmailStore` (email change), `IAdminUserPasswordStore` (password reset) and
`IAdminUserBlockStore` (block). `CustomerStore` and `PartnerStore` are your classes. The demo host has
working examples. The rules for stores are in [modules.md](modules.md#user-stores).

| You want | Guide |
|---|---|
| A list and detail pages of your own EF Core entities | [entities.md](entities.md) |
| Your own pages, tabs, widgets and actions | [modules.md](modules.md) |
| App users in ASP.NET Core Identity | [ASP.NET Core Identity](#aspnet-core-identity) |
| Dashboard widgets | [dashboard.md](dashboard.md) |
| Subscriptions (StoreBilling) | [store-billing.md](store-billing.md) |
| Files | [files.md](files.md) |
| Feature flags and remote config | [feature-flags.md](feature-flags.md) |
| Quizzes | [quiz.md](quiz.md) |
| AI agents (an MCP client) that read and change admin data | [mcp.md](mcp.md) |

The [demo host](demo.md) uses all of them. Read its `Program.cs` next to these guides.

## Security notes

- **Separate authentication.** The admin has its own cookie scheme (`AdminKit`) with its own admin
  accounts, TOTP and lockout. Admins are not app users. The admin cookie is limited to the admin
  path. AdminKit does not change your default authentication scheme or authorization policy.
- **HTTPS only.** The cookie is `Secure`, so run the admin behind HTTPS. The admin sends HSTS
  (`o.Hsts`). Behind a reverse proxy, run `UseForwardedHeaders` with `KnownProxies` or
  `KnownNetworks` set to your real proxies only, before `MapAdminKit`.
- **Reduce the exposure.** `o.RequireHost("admin.example.com")` answers 404 for other host names.
  `o.AllowNetworks("10.0.0.0/8")` answers 404 for other client addresses. Use the IP allowlist
  only with trusted forwarded headers. Details:
  [Host and IP allowlist](architecture.md#host-and-ip-allowlist).
- **Data Protection keys.** TOTP secrets and admin cookies need persisted keys. Outside
  Development the start fails without them. Use `PersistKeysTo...` on your own storage, or
  `o.StoreDataProtectionKeysInAdminSchema()`. Both need a `ProtectKeysWith...` method (a
  certificate or a key service), so the keys are encrypted at rest: with the keys in the same
  database, a copy of the database would hold the keys and the secrets. The demo host skips this
  for local use only, and AdminKit logs a warning. See [the key check](architecture.md#data-protection-keys-persistence-check).
- **Multi-factor.** MFA is required by default. Sensitive permissions (block, change email,
  reset password, and any permission you mark `sensitive`) need a session that passed a TOTP step.
- **AI agents.** `AdminKit.Mcp` gives an agent the permissions of one admin through a personal
  token. Tokens are read only by default, and each write needs an opt-in for each entity. The
  `confirm` argument of a write tool is not an approval by a person. See
  [mcp.md](mcp.md#prompt-injection-posture).
- **No secrets in the repository.** Keep the connection string in user secrets or the environment
  of the host. The `docker-compose.yml`, the `appsettings.Development.json` credentials and the demo admin
  password are for the local demo host only.

The full model: [Security model](architecture.md#security-model).

## ASP.NET Core Identity

If your app users are in ASP.NET Core Identity, you do not write a store. Add the package
`AdminKit.Identity` and register a type over `UserManager<TUser>`:

```csharp
builder.Services.AddIdentityCore<Member>()
    .AddEntityFrameworkStores<MemberDbContext>()
    .AddDefaultTokenProviders();

builder.Services.AddAdminKit(/* as in step 2 */)
    .AddIdentityUsers<Member>("member", filter: u => true, configure: o =>
    {
        o.Type.DisplayName = "Members";
        o.SendEmailChangeConfirmation = (c, ct) => c.Services
            .GetRequiredService<SampleMailer>().SendEmailChangeAsync(c.User, c.NewEmail, c.Token, ct);
        o.NotifyOldEmail = (c, ct) => c.Services
            .GetRequiredService<SampleMailer>().SendEmailChangeNoticeAsync(c.User, ct);
        o.SendPasswordReset = (c, ct) => c.Services
            .GetRequiredService<SampleMailer>().SendPasswordResetAsync(c.User, c.ConfirmedEmail, c.ConfirmedPhoneNumber, c.Token, ct);
    });
```

- **The filter is required.** It selects the users of the type, and the store applies it to every
  read and write. Use `u => true` only when all users of `TUser` are of this one type; for one
  table with several types, filter on a read-only column (`u => u.Kind == "customer"`) and do not
  let the filters overlap.
- **Capabilities.** Profile edit and block are on. Change email needs
  `SendEmailChangeConfirmation` and `NotifyOldEmail` (or `SkipOldEmailNotice = true`); password
  reset needs `SendPasswordReset`. You send the messages; the store gives you the token for the
  link. Never log the token. Send a reset only to `ConfirmedEmail` or `ConfirmedPhoneNumber` (one
  of them can be null), never to `User.Email`, which can be unconfirmed.
- **Sessions.** A block sets a new security stamp. Open cookie sessions end at your next stamp
  check (`SecurityStampValidatorOptions.ValidationInterval`, 30 minutes by default; set 5 minutes
  or less). Bearer tokens and JWTs are not checked against the stamp: end them in
  `OnBlockChanged`.

The demo host has a `member` type over Identity, with its own tables in the schema `members`
([`Members.cs`](../samples/AdminKit.Sample/Members.cs)). The full guide:
[ASP.NET Core Identity users](identity.md).
