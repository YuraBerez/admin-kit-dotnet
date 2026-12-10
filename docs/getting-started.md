# Getting started

This guide adds AdminKit to an ASP.NET Core host, migrates the admin database and creates the
first SuperAdmin. The runnable result is the sample host in
[`samples/AdminKit.Sample`](../samples/AdminKit.Sample). Read its `Program.cs` next to this guide.

> **Status: pre-release.** The packages 0.1.0 and 0.2.0 are on nuget.org. The API is not stable
> yet (0.x versions can have breaking changes).

## Requirements

- .NET 10 and one database: PostgreSQL 16 or later, SQL Server 2019 or later (or Azure SQL
  Database), or SQLite for a small or local host. See [Databases](../README.md#databases) for the
  differences.
- An ASP.NET Core host. Your host does not need Blazor: AdminKit runs its own pages in its own
  pipeline branch.

## 1. Install

```bash
dotnet add package AdminKit
dotnet add package AdminKit.PostgreSql   # or AdminKit.SqlServer, or AdminKit.Sqlite
```

Use the same version for all AdminKit packages. In step 2, select the database with
`o.UseNpgsql(...)`, `o.UseSqlServer(...)` or `o.UseSqlite(...)`.

If the host project has no Razor components of its own, also set `RequiresAspNetWebAssets` in the
project file. The admin shell loads `_framework/blazor.web.js`, and the SDK adds that file to the
host only with this property (without it, `/admin/_framework/blazor.web.js` answers 404 and the
interactive pages do not start). A package cannot set it, because the SDK reads it in the
restore; the build warns with `ADMINKIT001` when it is missing.

```xml
<PropertyGroup>
  <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
</PropertyGroup>
```

A module or a host library that only implements AdminKit contracts (modules, user stores) needs
only `AdminKit.Abstractions`. For app users in ASP.NET Core Identity, also add
`AdminKit.Identity` (see [ASP.NET Core Identity](#aspnet-core-identity)).

## 2. Register and map

```csharp
// Program.cs
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAdminKit(o =>
{
    o.UseNpgsql(builder.Configuration.GetConnectionString("AdminKit")!);
    o.TotpIssuer = "My App Admin";
});

var app = builder.Build();

// Runs "dotnet MyApi.dll admin-kit <command>" and returns true; a normal start returns false.
if (await app.RunAdminKitCommandsAsync(args))
{
    return;
}

app.MapAdminKit("/admin");   // once, after your own middleware and endpoints
await app.RunAsync();
```

- `AddAdminKit` registers the services, the options and the start checks. It returns an
  `AdminKitBuilder` for modules and user stores.
- `MapAdminKit` puts the admin in its own pipeline branch under the prefix. A request under the
  prefix never reaches your middleware or endpoints. Call it once.
- The admin uses its own tables in the schema `admin` of the database. Your own tables stay in
  your own schema.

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

## 3. Register your app user types

An app user type is a kind of user of your application (for example `customer`). One store class
serves one type. The store reads and changes the users; AdminKit adds the list, the detail page,
the permissions and the audit.

Chain the stores on the `AddAdminKit(...)` call from step 2. Do not call `AddAdminKit` again.

```csharp
builder.Services.AddAdminKit(/* as in step 2 */)
    .AddUserStore<CustomerStore>("customer", t => t.DisplayName = "Customers")
    .AddUserStore<PartnerStore>("partner", t => t.DisplayName = "Partners");
```

A store always implements `IAdminUserStore` (search and find). It adds one interface for each
capability it supports: `IAdminUserProfileStore` (edit), `IAdminUserEmailStore` (email change),
`IAdminUserPasswordStore` (password reset) and `IAdminUserBlockStore` (block). The sample has two
types with own stores: `customer` (an EF Core table, all four capabilities) and `partner` (an
in-memory list, block only), and a third type `member` over ASP.NET Core Identity (see
[ASP.NET Core Identity](#aspnet-core-identity)). The rules for stores are in
[modules.md](modules.md#user-stores).

To show your own EF Core entities (a list with search, filters and paging, and a detail page),
chain `.AddEntity<TContext, TEntity>(key, e => ...)`. AdminKit reads them through your context and
adds no table. See [entities.md](entities.md); the sample registers the entity `product`.

To add your own pages, tabs, widgets and actions, write a module and register it with
`.AddModule<T>()`. See [modules.md](modules.md). The sample has one module in
[`samples/AdminKit.Sample.Module`](../samples/AdminKit.Sample.Module).

## 4. Migrate the admin database

AdminKit owns its migrations. Run them as a separate step before the new version starts:

```bash
dotnet MyApi.dll admin-kit migrate
```

For a local run you can let the host migrate at start instead:
`o.ApplyMigrationsOnStart = builder.Environment.IsDevelopment();`.

In production on PostgreSQL or SQL Server, use two database users: a migration user that owns
the schema `admin` (`o.MigrationsConnectionString`) and a runtime user with limited rights
(`admin-kit migrate --grant-to <runtime-user>`). The runtime user then cannot change or switch
off the audit triggers. See [Database roles](architecture.md#database-roles). SQLite has no
users: `--grant-to` is refused, and the audit triggers stop bugs only.

## 5. Create the first SuperAdmin

The page `/admin/setup` exists only while the database has no active SuperAdmin. It needs a
single-use token that you create on the server:

```bash
dotnet MyApi.dll admin-kit setup-token --expires 30m
```

1. The command prints the token on standard output. It never logs it.
2. Open `https://<your host>/admin/setup`, enter the token, then the email, the display name and a
   password.
3. Sign in. The first sign-in enrolls the authenticator app (TOTP) and shows the recovery codes.
   Save the codes.

You can instead run `admin-kit create-superadmin --email owner@example.com`. The command
reads the password from the environment variable `ADMINKIT_SUPERADMIN_PASSWORD` or from standard
input. It never takes the password as an argument.

When the SuperAdmin is locked out, `admin-kit unlock`, `admin-kit reset-mfa` and
`admin-kit reset-password` (all with `--email`) are the way back in. All commands:
[architecture.md](architecture.md#migrations).

## 6. Run the sample

In the first terminal, start PostgreSQL and the host. The host keeps running:

```bash
docker compose up -d            # PostgreSQL on 127.0.0.1:5432 (ADMINKIT_PG_PORT changes the port)
dotnet run --project samples/AdminKit.Sample
```

In a second terminal, while the host runs, create the setup token:

```bash
dotnet run --project samples/AdminKit.Sample -- admin-kit setup-token
```

Open `http://localhost:5080/admin` and finish the setup with the token. In Development the sample
migrates the admin database at start and seeds three customers (`customer` type) and two members
(`member` type, in ASP.NET Core Identity). The partners are in memory. If port 5432 is in use, set `ADMINKIT_PG_PORT` for `docker compose` and the same port in
`ConnectionStrings__AdminKit`.

The sample module adds the menu group "Sample" with the page "Orders", the tab "Orders" on a
customer, the dashboard widget "Open orders" and the action "Flag customer". The permission
`sample.orders.read` goes to the built-in role Admin. The permission `sample.customers.flag` is
sensitive and goes to nobody: a SuperAdmin has it, or you give it to a custom role.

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
  database, a copy of the database would hold the keys and the secrets. The sample skips this for
  local use only, and AdminKit logs a warning. See [the key check](architecture.md#data-protection-keys-persistence-check).
- **Multi-factor.** MFA is required by default. Sensitive permissions (block, change email,
  reset password, and any permission you mark `sensitive`) need a session that passed a TOTP step.
- **No secrets in the repository.** Keep the connection string in user secrets or the environment
  of the host. The `docker-compose.yml` and `appsettings.Development.json` credentials are for the
  local sample only.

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

The sample has a `member` type over Identity, with its own tables in the schema `members`
([`Members.cs`](../samples/AdminKit.Sample/Members.cs)). The full guide:
[ASP.NET Core Identity users](identity.md).
