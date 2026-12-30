# Writing a module

A module adds permissions, admin pages, menu entries, user tabs, dashboard widgets and actions
on app users to AdminKit. The built-in features (roles, admins, settings, audit, users) use the
same API. This guide gives the rules for module authors.
Architecture: [architecture.md](architecture.md#module-api). Decision:
[ADR-0006](adr/0006-module-api.md).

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
            .AddMenuItem<TicketList>("MenuTickets", "support")
            .AddUserTab<UserTicketsTab>("TabTickets", "support.tickets.read", userType: "customer")
            .AddDashboardWidget<OpenTicketsWidget>("WidgetOpenTickets", "support.tickets.read")
            .AddPermission("support.users.flag", "PermissionUsersFlag", AdminBuiltInRoles.Admin)
            .AddAction(new AdminActionDefinition<AdminUserRef>
            {
                Id = "support.users.flag",
                Title = "ActionFlag",
                Permission = "support.users.flag",
                Scope = AdminActionScope.RowAndBulk,
                RequiresReason = true,
                UserType = "customer",
                RunAsync = static async (context, ct) =>
                {
                    var tickets = context.Services.GetRequiredService<TicketService>();
                    return await tickets.FlagAsync(context.Target.UserId, context.Reason!, ct)
                        ? AdminActionResult.Success(after: new { Flagged = true })
                        : AdminActionResult.Failure("ActionFlagAlreadyFlagged");
                },
            });

        builder.Services.TryAddScoped<TicketService>();
    }
}

// Program.cs
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString)) // or UseSqlServer, UseSqlite
    .AddModule<SupportModule>();
```

```razor
@page "/support/tickets"
@attribute [AdminPermission("support.tickets.read")]
```

```razor
@* UserTicketsTab.razor: a user tab, no @page *@
@code {
    [Parameter] public AdminUserRef User { get; set; } = default!;
}
```

## The module project

A module is a class library. Pages, tabs and widgets are Razor components, so the library uses
the Razor SDK. A complete working module is in
[`samples/AdminKit.Sample.Module`](../samples/AdminKit.Sample.Module); the host that registers it
is [`samples/AdminKit.Sample`](../samples/AdminKit.Sample).

```xml
<Project Sdk="Microsoft.NET.Sdk.Razor">
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <PackageReference Include="AdminKit" Version="[0.1.0, 0.2.0)" />
  </ItemGroup>
</Project>
```

- A library with no pages (for example one that only adds permissions and actions) needs only
  `AdminKit.Abstractions`. A page uses the shell component `AdminKit.Components.AdminPage`
  (`Title`, optional `Actions`, content), which is in the `AdminKit` package.
- Start every `.razor` file with its own `@using` lines. Set `@namespace` when the folder name
  is not the namespace you want.
- Keep the module class and the pages in the same assembly, and call
  `AddPages(typeof(MyModule).Assembly)`. The host registers the module with `AddModule<T>()`.
- A page, a tab and a widget get their services with `@inject`. Register the services in
  `Configure` with `builder.Services`.
- `AddMenuGroup(id, title, icon, order)` creates a group;
  `AddMenuItem<TPage>(title, group, icon, order)` adds a page to it. A title is a resource key (see `UseStrings`) or a plain text.

## Reserved IDs

Module IDs, permission names and widget IDs are public API ([ADR-0020](adr/0020-1x-compatibility-policy.md)).
The start of the host fails with a message that names the ID, the reason and the fix when a host
module uses a reserved ID.

- **The list.** The module IDs and menu group IDs `roles`, `admins`, `settings`, `audit`, `users`,
  `entities`, `system`, `admin`, `auth`, `setup`, `login`, `logout`, `invite`, `profile`,
  `dashboard`, `files`, `flags` and `billing` belong to AdminKit. The last three are the module IDs of
  the packages AdminKit.Files, AdminKit.FeatureFlags and AdminKit.StoreBilling. The module of such a
  package keeps its ID (the check reads the assembly of the module type); a host module with it gets
  an error that names the package, also when the host does not add the package. The list is fixed in 1.0.0 and does not grow in 1.x.
  The map of package IDs is not the same as the list: AdminKit.Quiz, AdminKit.Challenges and AdminKit.Mcp own `adminkit_quiz`, `adminkit_challenges` and `adminkit_mcp`, IDs inside the
  reserved prefix below, so a package of 1.x can have its own ID without a new entry in the list.
- **The prefix.** An ID that is `adminkit` or starts with `adminkit_` is reserved for built-in
  modules that a later version adds. `adminkits` and `my_adminkit` are not reserved.
- **Permissions and widgets.** The first segment of a permission name is the module ID, and a
  widget ID is `<module>.<key>`. So a host module cannot declare a permission or a widget in a
  reserved ID: its module ID is refused first.
- **Stable IDs.** An ID that AdminKit ships (module, permission, widget) is never renamed in 1.x.
- **To fix an error,** rename the module, and with it the permissions, menu groups and routes
  that start with the old ID. Permission names are stored in roles, so move the stored names too.

## Rules

1. **ID.** Lowercase, `^[a-z][a-z0-9_]*$`, at most 50 characters, unique. It is the first
   segment of every permission and menu group of the module, and the first segment of every
   route. See [Reserved IDs](#reserved-ids).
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
6. **Text.** Every title and description (permission, menu item, tab, widget, action) is a
   resource key or a plain text. Plain text works with no setup (the sample module uses it).
   For a translated module, `UseStrings<TResources>()` takes a marker type: an empty class
   (for example `public sealed class SupportStrings;`) with a `.resx` file for it in the module
   assembly (`SupportStrings.resx`, plus `SupportStrings.<culture>.resx` for each language).
   AdminKit reads it through `IStringLocalizer<TResources>`, so the standard ASP.NET Core
   localization rules find the file. The text `"PermissionTicketsRead"` in the example is a key of that file. A key that
   is not in the resources shows as it is, so a missing translation shows the key.
7. **No overrides.** You cannot replace a route, a permission or a group of another module: a
   clash stops the start. Do not register your own `IAdminAuthorization`, `IAdminAuditLog` or
   `IAdminContext`, and do not change the `AdminKit` authorization policy: the start fails.
8. **Checks in services.** A page permission protects the page. A Blazor event handler can
   still call any code, so every service method that changes data calls
   `IAdminAuthorization.EnsurePermissionAsync` first.
9. **User tabs.** `AddUserTab<TComponent>` adds a tab to the user detail page. The component
   is not routable and has a public `[Parameter] public AdminUserRef User { get; set; }`. The
   tab shows only when the admin has its permission and, when you give a `userType`, only for
   users of that type. AdminKit creates the component only when the admin selects its tab.
10. **Dashboard widgets.** `AddDashboardWidget<TComponent>` adds a widget to the dashboard. The
    component is not routable. The widget shows only when the admin has its permission. Load the
    data after the first render (`OnAfterRenderAsync` with `firstRender`), and show a loading
    state until then, so a slow widget does not block the page. A widget that a host can
    configure uses `AddKeyedDashboardWidget` and gets a stable ID. Guide: [dashboard.md](dashboard.md).
11. **Errors in tabs and widgets.** Each tab and widget renders in its own error boundary. An
    exception shows a general error text in that part only, and goes to the log with your module
    ID. The page and the other parts stay. An `AdminForbiddenException` from
    `EnsurePermissionAsync` is a denial, not an error: the part shows the access text (with a link
    to the step-up page when the permission needs an MFA session).
12. **Data in tabs and widgets.** The permission of a tab or widget only hides it. If the same
    component is also used on another page, the permission check is not there. So the service
    that reads the data calls `IAdminAuthorization.EnsurePermissionAsync` itself.
13. **Database access.** In a Blazor circuit a scoped `DbContext` lives as long as the browser
    tab. Inject `IDbContextFactory<T>` and create one context per operation.
14. **Actions.** `AddAction` adds a button for app users (`AdminActionDefinition<AdminUserRef>`)
    or for the rows of a host entity (`AdminActionDefinition<AdminEntityRef>` with `EntityKey` set
    to a registered entity key; see [entities.md](entities.md#actions)). The ID is `<module id>.[<scope>.]<verb>` (2 to 4 segments, at
    most 100 characters); it is also the audit action name. `Scope` is `Row` (default), `Bulk` or
    `RowAndBulk`. The only input is the reason (`RequiresReason`, 1 to 1,000 characters after
    trimming). An action that needs another input (for example a new email) is a dialog of your
    module that calls a service, and the service checks the permission and audits the call itself.
15. **What AdminKit checks for an action.** The button shows only when the admin has the
    permission and the user type (or the entity) fits. When the admin runs it, AdminKit checks
    everything again: the scope, the user type or entity, the reason, and the permission against
    the database for every target, also in bulk. For an entity row it also checks
    `entities.<key>.read` and finds the row through the scope of the entity first. A bulk selection of more than 100 users is refused. AdminKit writes an
    `attempted` audit entry before your call and a `succeeded` or `failed` entry after it.
16. **Writing `RunAsync`.** Return `AdminActionResult.Success(after, message)` or
    `AdminActionResult.Failure(message, after)`; a failure is audited as `failed` with its
    message as the reason, so return a failure (for example "already blocked") instead of a
    success that did nothing. An exception is audited as `failed`, logged, and the admin sees a
    general error text: do not put secrets in messages or exceptions, and put only safe values in
    `after` (it is redacted by member name, see the audit rules). Use a `static` lambda: the
    definition is a singleton, so resolve scoped services from `context.Services`. Your call runs
    outside any AdminKit transaction; your host code commits or not. Honor the cancellation
    token: a closed browser tab cancels the run, and a bulk run stops after the current user.

All problems that the start finds are reported together in one `OptionsValidationException`,
with the module ID and type in each line.

## User stores

The host adds its app user types with `AddUserStore` (architecture:
[App users](architecture.md#app-users), decision: [ADR-0007](adr/0007-user-stores-per-type.md)).

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddUserStore<CustomerStore>("customer", t => t.DisplayName = "Customers");

public sealed class CustomerStore(ShopDbContext db) : IAdminUserStore, IAdminUserBlockStore
{
    public Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken ct) { /* ... */ }
    public Task<AdminUserDetails?> FindAsync(string userId, CancellationToken ct) { /* ... */ }
    public Task<AdminUserResult> SetBlockedAsync(AdminUserBlockChange change, CancellationToken ct) { /* ... */ }
}
```

1. **Type scope.** The store sees and changes only users of its own type. An ID of another
   type is "not found": `FindAsync` returns null, a write returns `AdminUserResult.NotFound()`,
   and `SearchAsync` never returns it. If one class serves several keys (for example one users
   table with a type column), read the key with `[ServiceKey] string key` and filter by it in
   every method. Otherwise an admin with the permissions of one type can read or change users of
   another type.
2. **Capabilities.** Implement only the capability interfaces that the store supports. Do not
   write a method that throws `NotSupportedException`. `Capabilities` in the options can turn a
   capability off.
3. **No secrets.** Return no password, password hash, token or other secret. The contract has no
   member that carries one back to AdminKit.
4. **Cancellation.** Honor every `CancellationToken`. AdminKit cancels it at `StoreTimeout`
   (default 30 seconds) and stops waiting in any case; a store that ignores the token keeps its
   scope until it ends, and AdminKit logs a warning.
5. **Scope.** AdminKit resolves the store in a new DI scope for each call, so a scoped
   `DbContext` in the store lives for one call. Inject `IAdminContext` to know the acting admin,
   the remote IP and the correlation ID.
6. **Search and filters.** The store applies `Search`, `Filters`, `Blocked`, `SortBy` and the
   page. AdminKit checks the query against the fields first. `TotalCount` is optional; without
   it, the list pages with `HasMore`.
7. **Personal data.** AdminKit never logs the search text, filter values or field values, and
   never puts the search text or a Text filter value in a URL. Do the same in the store.
8. **Writes.** AdminKit calls `FindAsync` in the same scope before every write and skips the
   write when it returns null. `UpdateProfileAsync` gets only the changed editable fields, with
   values that passed the field rules, and `Version` from the details that the form showed:
   return `AdminUserResult.Conflict()` for a stale version. `RequestEmailChangeAsync` gets a
   trimmed, syntax-checked address that differs from the current one; send the confirmation to
   the new address and change the email only after the user confirms it. Set
   `NotifiesOldEmail` when the store also tells the old address.
9. **Results.** Return `NotFound`, `Invalid` (with messages by field key; they show on the
   fields), `Conflict` or `Rejected` instead of throwing. `Message` and the field messages are a
   strings key or text for the admin; they are never audited. An exception is audited as
   `failed` with its type name and the admin sees a general error.
10. **Block and unblock.** With `IAdminUserBlockStore`, AdminKit registers the actions
    `users.<key>.block` and `users.<key>.unblock` (permission `users.<key>.block`, MFA session).
    They show on each row of the list, in the bulk bar of the list selection (at most 100 users
    in one run) and on the detail page. `SetBlockedAsync` gets the user ID, `Blocked` and the
    admin's reason. Stop sign-in and end what the user can still do (sessions, refresh tokens,
    jobs) in the store: AdminKit only shows the general text "The user is blocked". Return
    `Conflict()` when the user is already blocked (or not blocked, for an unblock); the admin
    sees "already in this state" and the audit has `failed` / `conflict`. In a bulk run each
    user has its own permission check, store call and audit entries, and a failed user does not
    stop the others.
11. **Password reset.** With `IAdminUserPasswordStore`, AdminKit registers the row action
    `users.<key>.reset_password` (MFA session; no bulk run). `SendPasswordResetAsync` gets the
    user ID and the reason. Create the reset token and send the message to the address that the
    user confirmed; the token never goes back to AdminKit. Return `Rejected(message)` when you
    cannot send (for example no confirmed address).
12. **Actions of host modules.** A module can add its own actions on users with
    `AddAction<AdminUserRef>` (rule 14 in [Rules](#rules)). Set `UserType` to a registered user type key,
    or null for every type; a key that no `AddUserStore` registers stops the start. The bars of
    the user pages show module actions next to the built-in ones.
13. **Reasons.** Block, unblock, reset password and change email need a reason (1 to 1,000
    characters); a profile edit has an optional one. The reason goes to the audit as it is: tell
    admins to write a ticket reference, not personal data.

For users in ASP.NET Core Identity, the package `AdminKit.Identity` gives a ready store with
these rules built in: see [ASP.NET Core Identity users](identity.md).

## Host entities

A host registers its own EF Core entities with `AddEntity<TContext, TEntity>(key, ...)` on the
`AddAdminKit` builder, not in a module (guide: [entities.md](entities.md)). The module ID
`entities` and the route `/entities` are reserved. The permissions `entities.<key>.*` belong to
the built-in module `entities`; a module can use them in its own pages with
`[AdminPermission("entities.<key>.read")]`.

## MCP tools

A module cannot add tools to the MCP server of `AdminKit.Mcp` yet: the tool source contract is
internal in 2.0. Entities, the audit log and feature flags have tools. Host entities that a host
registers with `AddEntity` are readable over MCP by default; the host turns on writes for each
entity with `AddMcp` and can exclude an entity. See [mcp.md](mcp.md#opt-ins).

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
- The public contract of your module: its ID, its permission names, its action IDs (stored in
  the audit log) and its routes. Treat a
  rename as a breaking change. A removed permission stays in custom roles and grants nothing.
- A patch release of AdminKit never adds a start check that fails a host that started before.
