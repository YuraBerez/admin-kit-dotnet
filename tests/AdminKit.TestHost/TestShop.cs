using System.Data.Common;
using AdminKit.Components;
using AdminKit.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AdminKit.TestHost;

/// <summary>The status of a test product (stored as text).</summary>
public enum ProductStatus
{
    /// <summary>Not for sale yet.</summary>
    Draft,

    /// <summary>For sale.</summary>
    Active,

    /// <summary>Not for sale any more.</summary>
    Retired,
}

/// <summary>A test product: Guid key, enum, decimal, jsonb, an owned address, a sensitive note, a pair of numbers and child variants.</summary>
public sealed class Product
{
    /// <summary>The key.</summary>
    public Guid Id { get; set; }

    /// <summary>The name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The status.</summary>
    public ProductStatus Status { get; set; }

    /// <summary>The price.</summary>
    public decimal Price { get; set; }

    /// <summary>True for a product that the admin must never see (outside the base scope).</summary>
    public bool Internal { get; set; }

    /// <summary>Free attributes as JSON (<c>jsonb</c>).</summary>
    public string? Attributes { get; set; }

    /// <summary>A note that only admins with the update permission may read.</summary>
    public string? InternalNote { get; set; }

    /// <summary>The latitude of the store.</summary>
    public double? Lat { get; set; }

    /// <summary>The longitude of the store.</summary>
    public double? Lng { get; set; }

    /// <summary>The time of the last change.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The time of the soft delete, or null.</summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>The contact email of the supplier (a DataAnnotations check).</summary>
    [System.ComponentModel.DataAnnotations.EmailAddress]
    public string? SupplierEmail { get; set; }

    /// <summary>The warehouse address (owned).</summary>
    public Address Warehouse { get; set; } = new();

    /// <summary>The variants.</summary>
    public List<Variant> Variants { get; set; } = [];

    /// <summary>The labels (an owned collection: its key is the product ID and an ordinal).</summary>
    public List<Label> Labels { get; set; } = [];
}

/// <summary>A label of a product (owned collection).</summary>
public sealed class Label
{
    /// <summary>The text.</summary>
    public string Text { get; set; } = string.Empty;
}

/// <summary>An owned address.</summary>
public sealed class Address
{
    /// <summary>The city.</summary>
    public string City { get; set; } = string.Empty;
}

/// <summary>A variant of a product (child collection).</summary>
public sealed class Variant
{
    /// <summary>The key.</summary>
    public int Id { get; set; }

    /// <summary>The product.</summary>
    public Guid ProductId { get; set; }

    /// <summary>The stock keeping unit.</summary>
    public string Sku { get; set; } = string.Empty;

    /// <summary>The stock.</summary>
    public int Stock { get; set; }
}

/// <summary>A line of a ledger entry: its foreign key stops the delete of the entry (restrict).</summary>
public sealed class LedgerLine
{
    /// <summary>The key.</summary>
    public int Id { get; set; }

    /// <summary>The entry.</summary>
    public int LedgerEntryId { get; set; }
}

/// <summary>A test ledger entry: an int key, read through a context factory, without a count.</summary>
public sealed class LedgerEntry
{
    /// <summary>The key.</summary>
    public int Id { get; set; }

    /// <summary>The text.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>The day (a <c>timestamp without time zone</c> column).</summary>
    public DateTime BookedOn { get; set; }
}

/// <summary>The shop of the entity tests, in the schema <c>app</c> (registered with <c>AddDbContextPool</c>).</summary>
/// <param name="options">The options.</param>
public sealed class TestShopDbContext(DbContextOptions<TestShopDbContext> options) : DbContext(options)
{
    /// <summary>The products.</summary>
    public DbSet<Product> Products => Set<Product>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("app");
        modelBuilder.Entity<Product>(p =>
        {
            p.ToTable("products");
            p.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            p.Property(x => x.Attributes).HasColumnType("jsonb");
            p.Property(x => x.Name).HasMaxLength(120);
            p.Property(x => x.Price).HasPrecision(10, 2);
            p.Property<uint>("Version").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            p.OwnsOne(x => x.Warehouse, a => a.Property(x => x.City).HasColumnName("warehouse_city"));
            p.HasMany(x => x.Variants).WithOne().HasForeignKey(v => v.ProductId);
            p.OwnsMany(x => x.Labels, l => l.ToTable("product_labels"));
            p.HasQueryFilter(TestShop.SoftDeleteFilter, x => x.DeletedAt == null);
        });
        modelBuilder.Entity<Variant>().ToTable("variants");
        modelBuilder.Entity<Supplier>(s =>
        {
            s.ToTable("suppliers");
            s.Property(x => x.Name).HasMaxLength(80);
        });
        modelBuilder.Entity<SupplierContact>(c =>
        {
            c.ToTable("supplier_contacts");
            c.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId);
        });
    }
}

/// <summary>The ledger of the entity tests, in the schema <c>app</c> (registered with <c>AddDbContextFactory</c>).</summary>
/// <param name="options">The options.</param>
public sealed class TestLedgerDbContext(DbContextOptions<TestLedgerDbContext> options) : DbContext(options)
{
    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("app");
        modelBuilder.Entity<LedgerEntry>(e =>
        {
            e.ToTable("ledger");
            e.Property(x => x.BookedOn).HasColumnType("timestamp without time zone");
        });
        modelBuilder.Entity<LedgerLine>(e =>
        {
            e.ToTable("ledger_lines");
            e.HasOne<LedgerEntry>().WithMany().HasForeignKey(x => x.LedgerEntryId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>Delays every ledger query by a set time (the timeout test).</summary>
/// <param name="delay">The delay.</param>
internal sealed class SlowQueries(TimeSpan delay) : DbCommandInterceptor
{
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await Task.Delay(delay, cancellationToken);
        return result;
    }
}

/// <summary>Registers and seeds the test entities (setting <c>AdminKit:Entities</c>).</summary>
public static class TestShop
{
    /// <summary>The ID of the product outside the base scope.</summary>
    public static readonly Guid InternalProduct = Guid.Parse("00000000-0000-0000-0000-0000000000ff");

    /// <summary>The ID of the first product.</summary>
    public static readonly Guid Lamp = Guid.Parse("00000000-0000-0000-0000-000000000001");

    /// <summary>The ID of the first supplier.</summary>
    public static readonly Guid Acme = Guid.Parse("00000000-0000-0000-0000-00000000a001");

    /// <summary>The ID of a product that is soft-deleted.</summary>
    public static readonly Guid DeletedProduct = Guid.Parse("00000000-0000-0000-0000-0000000000de");

    /// <summary>The name of the host query filter that hides the deleted products.</summary>
    public const string SoftDeleteFilter = "SoftDelete";

    internal static void Add(IServiceCollection services, AdminKitBuilder adminKit, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("AdminKit")
            ?? throw new InvalidOperationException("The setting AdminKit:Entities needs ConnectionStrings:AdminKit.");
        var delay = TimeSpan.FromSeconds(configuration.GetValue("AdminKit:EntityDelaySeconds", 0));
        services.AddDbContextPool<TestShopDbContext>(o => o.UseNpgsql(connectionString).AddInterceptors(new UnreadableSuppliers()));
        services.AddScoped<SupplierCommands>();
        services.AddDbContextFactory<TestLedgerDbContext>(o =>
        {
            // The host default NoTracking: a write must still save (the scope guard tracks its row).
            o.UseNpgsql(connectionString).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
            if (delay > TimeSpan.Zero)
            {
                o.AddInterceptors(new SlowQueries(delay));
            }
        });

        adminKit
            .AddEntity<TestShopDbContext, Product>("product", e =>
            {
                e.DisplayName = "Products";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update | AdminEntityOperations.Delete | AdminEntityOperations.Export;
                e.SoftDelete(p => p.DeletedAt, SoftDeleteFilter);
                e.ExportMaxRows = configuration.GetValue("AdminKit:EntityExportMaxRows", 100_000);
                e.Title(p => p.Name);
                e.Query(q => q.Where(p => !p.Internal).AsNoTracking());
                e.Column(p => p.Name).Search().Sort();
                e.Column(p => p.Status).Filter()
                    .Chip(ProductStatus.Active, AdminStatusTone.Success, "On sale")
                    .Chip(ProductStatus.Retired, AdminStatusTone.Warning);
                e.Column(p => p.Price).Sort().Filter(AdminFilterKind.Range);
                e.Column(p => p.Warehouse.City).Label("City").Search().Sort();
                e.Column(p => p.UpdatedAt).DefaultSort(descending: true).Filter();
                e.Column(p => p.InternalNote).Sensitive();
                e.Field(p => p.Name).Required();
                e.Field(p => p.Status).AuditValues()
                    .Option(ProductStatus.Draft, "Draft")
                    .Option(ProductStatus.Active, "Active")
                    .Option(ProductStatus.Retired, "Retired");
                e.Field(p => p.Price).Range(0m, 100_000m).AuditValues();
                e.Field(p => p.Attributes).AuditValues();
                e.Field(p => p.InternalNote).Sensitive().Multiline();
                e.Field(p => p.SupplierEmail);
                e.Field(p => p.Warehouse.City).Label("City").Pattern("[A-Z][a-z ]*", "Use a city name with a capital letter.");
                e.Field(
                    "location",
                    p => p.Lat == null || p.Lng == null ? (AdminLatLng?)null : new AdminLatLng(p.Lat.Value, p.Lng.Value),
                    (p, v) =>
                    {
                        p.Lat = v?.Lat;
                        p.Lng = v?.Lng;
                    }).Label("Location");
                e.Validate((p, v) =>
                {
                    if (p.Status == ProductStatus.Active && p.Price == 0)
                    {
                        v.Add("price", "An active product needs a price.");
                    }
                });
                e.Children(p => p.Labels, c => c.Column(l => l.Text, "Label"));
                e.Children(p => p.Variants, c =>
                {
                    c.Label = "Variants";
                    c.Column(v => v.Sku, "SKU");
                    c.Column(v => v.Stock);
                });
                e.AddRowLink("Media", "/admin/products/media?id={id}", permission: "entities.product.update");
                e.AddAction(new AdminActionDefinition<AdminEntityRef>
                {
                    Id = "entities.product.retire",
                    Title = "Retire",
                    Permission = "entities.product.update",
                    Scope = AdminActionScope.RowAndBulk,
                    RequiresConfirmation = true,
                    RunAsync = static async (context, cancellationToken) =>
                    {
                        // A scope per run: a Blazor circuit must not keep a context.
                        await using var scope = context.Services.CreateAsyncScope();
                        var shop = scope.ServiceProvider.GetRequiredService<TestShopDbContext>();
                        var product = await shop.Products.SingleAsync(p => p.Id == Guid.Parse(context.Target.Id), cancellationToken);
                        product.Status = ProductStatus.Retired;
                        await shop.SaveChangesAsync(cancellationToken);
                        return AdminActionResult.Success(new { status = "Retired" });
                    },
                });
            })
            .AddEntity<TestLedgerDbContext, LedgerEntry>("ledger_entry", e =>
            {
                e.DisplayName = "Ledger";
                e.Count = AdminEntityCount.None;
                e.Timeout = TimeSpan.FromSeconds(configuration.GetValue("AdminKit:EntityTimeoutSeconds", 30));
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update | AdminEntityOperations.Delete;
                e.Column(x => x.Id).Sort();
                e.Column(x => x.Text).Filter();
                e.Column(x => x.BookedOn).Filter();
                e.Field(x => x.Id);
                e.Field(x => x.Text).MaxLength(100);
                e.Field(x => x.BookedOn);
            })
            .AddEntity<TestLedgerDbContext, LedgerLine>("ledger_line", e =>
            {
                e.DisplayName = "Ledger lines";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
                e.Column(x => x.Id).Sort();
                e.Column(x => x.LedgerEntryId).Label("Entry");
                e.Field(x => x.LedgerEntryId).Label("Entry").Reference<LedgerEntry>(x => x.Text);
            })
            .AddEntity<TestShopDbContext, Supplier>("supplier", e =>
            {
                // A Clean Architecture host: the writes go through the handler and the commands.
                e.DisplayName = "Suppliers";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update | AdminEntityOperations.Delete;
                e.Title(x => x.Name);
                e.SoftDelete(x => x.Archived);
                e.Column(x => x.Name).Search().Sort();
                e.Column(x => x.Email);
                e.Field(x => x.Name).Required().AuditValues().Editable();
                e.Field(x => x.Email).MaxLength(120).Editable();
                e.Field(x => x.ChangedBy).Label("Changed by");
                e.UseHandler<SupplierAdminHandler>();
            })
            .AddEntity<TestShopDbContext, SupplierContact>("supplier_contact", e =>
            {
                // A reference to a registered entity: its base scope (not archived) and its read permission apply.
                e.DisplayName = "Supplier contacts";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update | AdminEntityOperations.Export;
                e.Column(x => x.Name);
                e.Column(x => x.SupplierId).Label("Supplier");
                e.Field(x => x.Name);

                // No Reference call: the foreign key to the registered supplier (it has a title) is found from the EF model.
                e.Field(x => x.SupplierId).Label("Supplier");
            });
    }

    /// <summary>Creates the tables of both contexts when they are missing and seeds them when empty.</summary>
    internal static async Task InitializeAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var shop = scope.ServiceProvider.GetRequiredService<TestShopDbContext>();
        await using var ledger = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<TestLedgerDbContext>>().CreateDbContextAsync();
        var exists = await shop.Database.SqlQueryRaw<bool>("SELECT to_regclass('app.products') IS NOT NULL AS \"Value\"").SingleAsync();
        if (exists)
        {
            return;
        }

        await shop.Database.ExecuteSqlRawAsync("CREATE SCHEMA IF NOT EXISTS app");
        await shop.Database.ExecuteSqlRawAsync(shop.Database.GenerateCreateScript());
        await ledger.Database.ExecuteSqlRawAsync(ledger.Database.GenerateCreateScript());

        var time = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        shop.Products.AddRange(
            new Product
            {
                Id = Lamp,
                Name = "Desk lamp",
                Status = ProductStatus.Active,
                Price = 25.5m,
                UpdatedAt = time,
                Attributes = "{\"color\": \"black\"}",
                InternalNote = "supplier-secret",
                Lat = 48.137154,
                Lng = 11.576124,
                Warehouse = new Address { City = "Berlin" },
                Variants = [new Variant { Sku = "LAMP-S", Stock = 3 }, new Variant { Sku = "LAMP-L", Stock = 0 }],
                Labels = [new Label { Text = "label-zeta" }, new Label { Text = "label-alpha" }, new Label { Text = "label-mid" }],
            },
            new Product { Id = Guid.Parse("00000000-0000-0000-0000-000000000002"), Name = "100% cotton_shirt", Status = ProductStatus.Draft, Price = 12m, UpdatedAt = time.AddDays(1), Warehouse = new Address { City = "Paris" } },
            new Product { Id = Guid.Parse("00000000-0000-0000-0000-000000000003"), Name = "Chair", Status = ProductStatus.Retired, Price = 80m, UpdatedAt = time.AddDays(-1), Warehouse = new Address { City = "Amsterdam" } },
            new Product { Id = InternalProduct, Name = "Hidden prototype", Status = ProductStatus.Active, Price = 1m, Internal = true, UpdatedAt = time.AddDays(2), Warehouse = new Address { City = "Oslo" } },
            new Product { Id = DeletedProduct, Name = "Old stool", Status = ProductStatus.Retired, Price = 5m, UpdatedAt = time.AddDays(3), DeletedAt = time.AddDays(4), Warehouse = new Address { City = "Rome" } });
        await shop.SaveChangesAsync();
        await shop.Database.ExecuteSqlRawAsync("INSERT INTO app.suppliers (\"Id\", \"Name\", \"Email\", \"Archived\") VALUES ('00000000-0000-0000-0000-00000000a001', 'Acme', 'orders@example.com', false), ('00000000-0000-0000-0000-00000000a0de', 'Gone Ltd', NULL, true)");
        await shop.Database.ExecuteSqlRawAsync("INSERT INTO app.supplier_contacts (\"Id\", \"SupplierId\", \"Name\") VALUES (1, '00000000-0000-0000-0000-00000000a001', 'Ann'), (2, '00000000-0000-0000-0000-00000000a0de', 'Bob')");

        for (var i = 1; i <= 30; i++)
        {
            ledger.Add(new LedgerEntry { Text = "Entry " + i, BookedOn = new DateTime(2026, 11, i, 0, 0, 0, DateTimeKind.Unspecified) });
        }

        await ledger.SaveChangesAsync();
        ledger.Add(new LedgerLine { LedgerEntryId = 1 });
        await ledger.SaveChangesAsync();
    }
}
