using AdminKit;
using AdminKit.Components;
using AdminKit.Sample;
using AdminKit.Sample.Orders;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var SampleFilesDirectory = Path.Combine(Path.GetTempPath(), "adminkit-sample-files");
string ConnectionString() => builder.Configuration.GetConnectionString("AdminKit")
    ?? throw new InvalidOperationException("The connection string 'AdminKit' is not set.");

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(ConnectionString()));

// The sample application's own data: a DbContext in its own schema, separate from the admin schema.
builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(ConnectionString()));
builder.Services.AddSingleton<PartnerDirectory>();

// The members: app users in ASP.NET Core Identity, with their own tables (schema "members").
builder.Services.AddDbContext<MemberDbContext>(o => o.UseNpgsql(ConnectionString()));
builder.Services.AddIdentityCore<Member>()
    .AddEntityFrameworkStores<MemberDbContext>()
    .AddDefaultTokenProviders();
builder.Services.AddSingleton<SampleMailer>();

// StoreBilling with the in-memory entitlements store and a small catalog (see SampleBilling.cs).
builder.Services.AddSampleStoreBilling();

// The options of the "Checkout" section. The flags module (AddLiveOptions) makes IOptions<CheckoutOptions>
// show the current value.
builder.Services.AddOptions<CheckoutOptions>().BindConfiguration("Checkout");

builder.Services.AddAdminKit(o =>
{
    o.UsePostgreSql(ConnectionString());
    o.TotpIssuer = "AdminKit Sample";

    // Development only: the sample applies its AdminKit migrations at start. In production, run
    // "admin-kit migrate" as a separate step (see docs/getting-started.md).
    o.ApplyMigrationsOnStart = builder.Environment.IsDevelopment();

    // For local use only: the Data Protection keys (TOTP secrets, admin cookies) stay in the admin
    // schema, so they survive a restart. They are not encrypted, so a copy of the database holds the
    // keys and the data they protect (AdminKit logs a warning). In production, add a
    // services.AddDataProtection().ProtectKeysWith...(...) call (a certificate or a key service),
    // or use PersistKeysTo... on your own protected storage.
    o.StoreDataProtectionKeysInAdminSchema();
})
    // One custom module: a page, a menu item, two permissions, a user tab, a widget and an action.
    .AddModule<SampleModule>()
    // Two app user types, each with its own store. "customer" supports edit, email change,
    // password reset and block; "partner" supports block only.
    .AddUserStore<CustomerStore>("customer", t =>
    {
        t.DisplayName = "Customers";
        foreach (var field in CustomerStore.Fields)
        {
            t.Fields.Add(field);
        }
    })
    .AddUserStore<PartnerStore>("partner", t => t.DisplayName = "Partners")
    // A third type over ASP.NET Core Identity (package AdminKit.Identity, guide docs/identity.md).
    // All members are of this one type, so the filter is u => true. The senders get the token
    // for the link; the mailer never logs it.
    .AddIdentityUsers<Member>("member", filter: u => true, configure: o =>
    {
        o.Type.DisplayName = "Members";
        o.CreatedAt = u => u.CreatedAt;
        o.Type.Fields.Add(new AdminUserField
        {
            Key = "country",
            Label = "Country",
            Kind = AdminUserFieldKind.Choice,
            Editable = true,
            ShowInList = true,
            Filterable = true,
            Choices = [new("de", "Germany"), new("fr", "France")],
        });
        o.MapField("country", u => u.Country);
        o.SendEmailChangeConfirmation = (c, ct) => c.Services.GetRequiredService<SampleMailer>().SendEmailChangeAsync(c.User, c.NewEmail, c.Token, ct);
        o.NotifyOldEmail = (c, ct) => c.Services.GetRequiredService<SampleMailer>().SendEmailChangeNoticeAsync(c.User, ct);
        o.SendPasswordReset = (c, ct) => c.Services.GetRequiredService<SampleMailer>().SendPasswordResetAsync(c.User, c.ConfirmedEmail, c.ConfirmedPhoneNumber, c.Token, ct);
    })
    // A host entity: a list with search, filters, sort and paging, and a detail page with the
    // variants, read through SampleDbContext (guide: docs/entities.md). The purchase price is
    // sensitive: the list shows ***, the detail page only to admins that may update products.
    // The status is a select field with its own labels (the server accepts only these values) and a
    // status-chip column (the list, the detail page and the CSV export show the chip label).
    .AddEntity<SampleDbContext, Product>("product", e =>
    {
        e.DisplayName = "Products";
        e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
        e.Title(p => p.Name);
        e.Column(p => p.Name).Search().Sort();
        e.Column(p => p.Status).Filter()
            .Chip(ProductStatus.Active, AdminStatusTone.Success, "On sale")
            .Chip(ProductStatus.Retired, AdminStatusTone.Warning, "Retired")
            .ChipDefault(AdminStatusTone.Neutral);
        e.Column(p => p.Price).Sort().Filter(AdminFilterKind.Range);
        e.Column(p => p.UpdatedAt).DefaultSort(descending: true).Filter();
        e.Field(p => p.Name);
        e.Field(p => p.Status)
            .Option(ProductStatus.Draft, "Draft")
            .Option(ProductStatus.Active, "On sale")
            .Option(ProductStatus.Retired, "Retired");
        e.Field(p => p.Price);
        e.Field(p => p.PurchasePrice).Sensitive();
        e.Field(p => p.Attributes);
        e.Field(p => p.UpdatedAt);
        e.Children(p => p.Variants, c =>
        {
            c.Label = "Variants";
            c.Column(v => v.Sku, "SKU");
            c.Column(v => v.Stock);
        });
    })
    // The billing module: the catalog page, the dead-letter page, and the "Subscriptions" tab on
    // the customer detail page (customers are StoreBilling subjects of type "user").
    .AddBilling(b => b.MapUserType("customer").UseDeadLetters<SampleDeadLetterStore>())
    // Feature flags and remote config: the declared keys are in SampleFlags.cs; an admin with
    // flags.manage changes them on the page, and every process applies the change (docs/feature-flags.md).
    .AddFeatureFlags(builder.Configuration, f => SampleFlags.Declare(f))
    // The MCP server for AI agents at /admin/adminkit_mcp (docs/mcp.md). Every entity is readable with the
    // read tools; "product" also allows update_row (one opt-in write). The Version property (xmin) is the
    // concurrency token, so an update with a stale version is a conflict. An admin with adminkit_mcp.use
    // issues a token on /admin/profile/sessions; tokens are read only by default.
    .AddMcp(mcp => mcp.Entity("product", e => e.AllowUpdate()))
    // The Files module with the local store: files go to a temp folder and are served at /uploads
    // (docs/files.md). A real host sets a CDN or storage URL and a durable store.
    .AddFiles(o => o.PublicBaseUrl = "http://localhost:5080/uploads")
    .UseLocalFileSystem(o => o.RootDirectory = SampleFilesDirectory);

var app = builder.Build();

// "dotnet AdminKit.Sample.dll admin-kit migrate" applies the AdminKit migrations and exits.
if (await app.RunAdminKitCommandsAsync(args))
{
    return;
}

// The sample tables, and sample data in Development.
var isDevelopment = app.Environment.IsDevelopment();
var freshDemo = await SampleData.InitializeAsync(app.Services, seed: isDevelopment, app.Lifetime.ApplicationStopping);
await MemberData.InitializeAsync(app.Services, seed: isDevelopment, app.Lifetime.ApplicationStopping);

// The demo SuperAdmin has a public password. Create it only in Development, and only on a new demo database.
// The environment check is here, at the call site, so that it is readable in one place.
if (isDevelopment && freshDemo && app.Configuration.GetValue<bool>("Demo:CreateAdmin"))
{
    await DemoAdmin.CreateAsync(app, app.Configuration["Demo:AdminEmail"]!, app.Configuration["Demo:AdminPassword"]!);
}

app.UseAdminLocalFiles("/uploads", SampleFilesDirectory);
app.MapAdminKit();

// The public keys of the feature flags as JSON for clients. The endpoint needs authorization by
// default; the sample opens it, because it has no client login (docs/feature-flags.md).
app.MapAdminKitRemoteConfig("/remote-config").AllowAnonymous();

// The admin is under /admin. A request without an admin session goes to its login page.
app.MapGet("/", () => Results.Redirect("/admin/"));

// Returns 200 when the PostgreSQL database answers.
app.MapGet("/health", async (NpgsqlDataSource dataSource, CancellationToken cancellationToken) =>
{
    await using var command = dataSource.CreateCommand("SELECT 1");
    await command.ExecuteScalarAsync(cancellationToken);
    return Results.Ok("healthy");
});

await app.RunAsync();

/// <summary>Entry point; public so that integration tests can start the host.</summary>
public partial class Program;
