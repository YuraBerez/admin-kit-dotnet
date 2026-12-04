# Writing a module

A module adds permissions, admin pages and menu entries to AdminKit. The built-in features
(roles, admins, settings, audit) use the same API. This guide gives the rules for module authors.
Architecture: [architecture.md](architecture.md#module-api). Decision:
[ADR-0006](adr/0006-module-api.md). User tabs, dashboard widgets and actions come in a later
part of this guide, with their extension points.

## A minimal module

```csharp
public sealed class SupportModule : IAdminModule
{
    public string Id => "support";
    public string DisplayName => "ModuleSupport";

    public void Configure(IAdminModuleBuilder builder)
    {
        builder
            .UseStrings<SupportStrings>()
            .AddPermission("support.tickets.read", "PermissionTicketsRead", AdminBuiltInRoles.Admin)
            .AddPermission("support.tickets.close", "PermissionTicketsClose", AdminBuiltInRoles.None, sensitive: true)
            .AddPages(typeof(SupportModule).Assembly)
            .AddMenuGroup("support", "MenuSupport", order: 10)
            .AddMenuItem<TicketList>("MenuTickets", "support");

        builder.Services.TryAddScoped<TicketService>();
    }
}

// Program.cs
builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString))
    .AddModule<SupportModule>();
```

```razor
@page "/support/tickets"
@attribute [AdminPermission("support.tickets.read")]
```

## Rules

1. **ID.** Lowercase, `^[a-z][a-z0-9_]*$`, at most 50 characters, unique. It is the first
   segment of every permission and menu group of the module, and the first segment of every
   route. These IDs are reserved: `roles`, `admins`, `settings`, `audit`, `users`, `admin`,
   `auth`, `setup`, `login`, `logout`, `invite`, `profile`, `dashboard`.
2. **Configure runs once,** in `AddModule`, before the container exists. Do not resolve
   services in it. Add services to `builder.Services`; use `TryAdd*` for a service that two
   modules can share. Do not keep the builder: a call after `Configure` returned throws.
3. **Permissions.** `<module>[.<scope>].<action>`, for example `support.tickets.read`.
   `grantTo` has no default: decide which built-in roles get the permission. Mark a permission
   `sensitive` when it needs an MFA session. Permission names are stored in roles, so a rename is
   a breaking change of your module.
4. **Pages.** Put the admin pages in their own Razor Class Library and call `AddPages` with
   that assembly. Every routable component of the assembly needs `[AdminPermission("...")]`, and
   every route is `/<module id>` or starts with `/<module id>/`. AdminKit rejects the host
   application assembly, because the router would also add the host's own pages.
5. **Menu.** `AddMenuItem<TPage>` takes a page of your module with a route without parameters.
   The item shows only when the admin may open the page. A group ID is `<module id>` or
   `<module id>.<name>`. Your items can join a group of another module, or the core group
   `admin`, by its ID.
6. **Text.** Call `UseStrings<TResources>()` and use resource keys for titles and descriptions.
   A key that is not in the resources shows as it is.
7. **No overrides.** You cannot replace a route, a permission or a group of another module: a
   clash stops the start. Do not register your own `IAdminAuthorization`, `IAdminAuditLog` or
   `IAdminContext`, and do not change the `AdminKit` authorization policy: the start fails.
8. **Checks in services.** A page permission protects the page. A Blazor event handler can
   still call any code, so every service method that changes data calls
   `IAdminAuthorization.EnsurePermissionAsync` first.
9. **Database access.** In a Blazor circuit a scoped `DbContext` lives as long as the browser
   tab. Inject `IDbContextFactory<T>` and create one context per operation.

All problems that the start finds are reported together in one `OptionsValidationException`,
with the module ID and type in each line.

## Trust model

A module runs with full process trust. Its `Configure` can register any service, and its
components run any code. AdminKit cannot stop a malicious module; the start checks only catch
careless mistakes. Use only modules that you trust.

## Versions

- All AdminKit packages have one version. Before 1.0, a minor version can break the API, so
  reference a range inside one minor version, for example `[0.1.0, 0.2.0)`. Every break is in
  `CHANGELOG.md`.
- `IAdminModule` never gets a new member. New extension points are new members of
  `IAdminModuleBuilder`, which only AdminKit implements.
- The public contract of your module: its ID, its permission names and its routes. Treat a
  rename as a breaking change. A removed permission stays in custom roles and grants nothing.
- A patch release of AdminKit never adds a start check that fails a host that started before.
