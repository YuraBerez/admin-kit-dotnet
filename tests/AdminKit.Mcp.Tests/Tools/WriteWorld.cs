using System.Text.Json;
using AdminKit.Entities;
using AdminKit.Mcp.Tests.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>The kind of an item.</summary>
public enum ItemKind
{
    Plain = 0,
    Fragile = 1,
}

/// <summary>The address of an item: an owned type.</summary>
public sealed class ItemAddress
{
    public string? City { get; set; }
}

/// <summary>An item of a tenant, with a field of every rule of the write tools.</summary>
public sealed class Item
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Sku { get; set; }

    public int Count { get; set; }

    public string? Code { get; set; }

    public decimal Price { get; set; }

    public ItemKind Kind { get; set; }

    public DateTimeOffset? At { get; set; }

    public string? Secret { get; set; }

    /// <summary>Read by the query filter of the tenant.</summary>
    public int? TenantId { get; set; } = 1;

    public int? OwnerId { get; set; }

    public Owner? Owner { get; set; }

    public int? CategoryId { get; set; }

    public Category? Category { get; set; }

    public int? ShelfId { get; set; }

    public Shelf? Shelf { get; set; }

    public int? HiddenId { get; set; }

    public Hidden? Hidden { get; set; }

    public int? LotA { get; set; }

    public int? LotB { get; set; }

    public string? CategoryCode { get; set; }

    public ItemAddress? Address { get; set; }

    public long Version { get; set; }
}

/// <summary>An owner of a tenant (the item field to it has NoReference()).</summary>
public sealed class Owner
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int TenantId { get; set; }
}

/// <summary>A category with a title and an alternate key.</summary>
public sealed class Category
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Code { get; set; } = string.Empty;

    public int TenantId { get; set; }
}

/// <summary>A shelf: a registered entity without a title, with a base scope.</summary>
public sealed class Shelf
{
    public int Id { get; set; }

    public string Label { get; set; } = string.Empty;

    public bool Public { get; set; }
}

/// <summary>An entity that is excluded from MCP.</summary>
public sealed class Hidden
{
    public int Id { get; set; }

    public string Label { get; set; } = string.Empty;
}

/// <summary>An entity with a composite key that is not registered.</summary>
public sealed class Lot
{
    public int A { get; set; }

    public int B { get; set; }
}

/// <summary>A parent with a hard delete and a Restrict dependent.</summary>
public sealed class Parent
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Child> Children { get; set; } = [];
}

/// <summary>A child of a parent (Restrict).</summary>
public sealed class Child
{
    public int Id { get; set; }

    public int ParentId { get; set; }
}

/// <summary>A soft-deleted entity with a named filter: it has the restore action.</summary>
public sealed class Bin
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>An entity that writes through a handler.</summary>
public sealed class Handled
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Note { get; set; }

    public long Version { get; set; }
}

/// <summary>An entity with a base scope that reads a member.</summary>
public sealed class Scoped
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Region { get; set; } = "eu";

    public string Zone { get; set; } = "a";

    public long Version { get; set; }
}

/// <summary>Hard delete with a Cascade dependent.</summary>
public sealed class Cascader
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<CascadeChild> Children { get; set; } = [];
}

public sealed class CascadeChild
{
    public int Id { get; set; }

    public int CascaderId { get; set; }
}

/// <summary>Hard delete with a SetNull dependent.</summary>
public sealed class Nuller
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

public sealed class NullChild
{
    public int Id { get; set; }

    public int? NullerId { get; set; }

    public Nuller? Nuller { get; set; }
}

/// <summary>Hard delete with a many-to-many (a join entity that cascades).</summary>
public sealed class Mesh
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Peer> Peers { get; set; } = [];
}

public sealed class Peer
{
    public int Id { get; set; }

    public List<Mesh> Meshes { get; set; } = [];
}

/// <summary>Hard delete with an owned type only.</summary>
public sealed class Boxed
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public ItemAddress? Address { get; set; }
}

/// <summary>A soft-deleted entity whose title reads another entity.</summary>
public sealed class Trash
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset? DeletedAt { get; set; }

    public int OwnerId { get; set; }

    public Owner? Owner { get; set; }
}

/// <summary>Hard delete with an optional dependent without OnDelete (ClientSetNull, the EF default).</summary>
public sealed class Keeper
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Loose> Kids { get; set; } = [];
}

/// <summary>An optional dependent of a keeper that no registration shows.</summary>
public sealed class Loose
{
    public int Id { get; set; }

    public int? KeeperId { get; set; }
}

/// <summary>Hard delete with an AutoInclude navigation to optional dependents (ClientSetNull).</summary>
public sealed class Holder
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Grip> Grips { get; set; } = [];
}

/// <summary>An optional dependent of a holder.</summary>
public sealed class Grip
{
    public int Id { get; set; }

    public int? HolderId { get; set; }
}

/// <summary>Hard delete with an optional Restrict dependent: EF still sets a tracked dependent to null.</summary>
public sealed class Pin
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Tack> Tacks { get; set; } = [];
}

/// <summary>An optional Restrict dependent of a pin.</summary>
public sealed class Tack
{
    public int Id { get; set; }

    public int? PinId { get; set; }
}

/// <summary>Hard delete with an optional ClientNoAction dependent: the delete of a used row is in use.</summary>
public sealed class Anchor
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Chain> Chains { get; set; } = [];
}

/// <summary>An optional ClientNoAction dependent of an anchor.</summary>
public sealed class Chain
{
    public int Id { get; set; }

    public int? AnchorId { get; set; }
}

/// <summary>A second host context that maps the owners too.</summary>
public sealed class FarDb(DbContextOptions<FarDb> options) : DbContext(options)
{
    public DbSet<Owner> Owners => Set<Owner>();
}

/// <summary>The host context of the write tool tests.</summary>
public sealed class WriteDb(DbContextOptions<WriteDb> options) : DbContext(options)
{
    public const string TenantFilter = "Tenant";
    public const string NotDeleted = "NotDeleted";

    public DbSet<Item> Items => Set<Item>();

    public DbSet<Owner> Owners => Set<Owner>();

    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Shelf> Shelves => Set<Shelf>();

    public DbSet<Hidden> Hiddens => Set<Hidden>();

    public DbSet<Lot> Lots => Set<Lot>();

    public DbSet<Parent> Parents => Set<Parent>();

    public DbSet<Child> Children => Set<Child>();

    public DbSet<Bin> Bins => Set<Bin>();

    public DbSet<Handled> Handled => Set<Handled>();

    public DbSet<Scoped> Scoped => Set<Scoped>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Item>(e =>
        {
            e.HasQueryFilter(TenantFilter, i => i.TenantId == 1);
            e.Property(i => i.Version).IsConcurrencyToken();
            e.Property(i => i.Name).HasMaxLength(60);
            e.Property(i => i.Price).HasPrecision(6, 2);
            e.HasIndex(i => i.Sku).IsUnique();
            e.OwnsOne(i => i.Address);
            e.HasOne(i => i.Owner).WithMany().HasForeignKey(i => i.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(i => i.Category).WithMany().HasForeignKey(i => i.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(i => i.Shelf).WithMany().HasForeignKey(i => i.ShelfId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(i => i.Hidden).WithMany().HasForeignKey(i => i.HiddenId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Lot>().WithMany().HasForeignKey(i => new { i.LotA, i.LotB }).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Category>().WithMany().HasForeignKey(i => i.CategoryCode).HasPrincipalKey(c => c.Code).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Owner>().HasQueryFilter(TenantFilter, o => o.TenantId == 1);
        modelBuilder.Entity<Category>().HasQueryFilter(TenantFilter, c => c.TenantId == 1);
        modelBuilder.Entity<Lot>().HasKey(l => new { l.A, l.B });
        modelBuilder.Entity<Parent>().HasMany(p => p.Children).WithOne().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Bin>().HasQueryFilter(NotDeleted, b => b.DeletedAt == null);
        modelBuilder.Entity<Handled>().Property(h => h.Version).IsConcurrencyToken();
        modelBuilder.Entity<Scoped>().Property(s => s.Version).IsConcurrencyToken();
        modelBuilder.Entity<Cascader>().HasMany(c => c.Children).WithOne().HasForeignKey(c => c.CascaderId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<NullChild>().HasOne(c => c.Nuller).WithMany().HasForeignKey(c => c.NullerId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<Mesh>().HasMany(m => m.Peers).WithMany(p => p.Meshes);
        modelBuilder.Entity<Boxed>().OwnsOne(b => b.Address);
        modelBuilder.Entity<Trash>().HasQueryFilter(NotDeleted, t => t.DeletedAt == null);
        modelBuilder.Entity<Trash>().HasOne(t => t.Owner).WithMany().HasForeignKey(t => t.OwnerId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Keeper>().HasMany(k => k.Kids).WithOne().HasForeignKey(l => l.KeeperId);
        modelBuilder.Entity<Holder>().HasMany(h => h.Grips).WithOne().HasForeignKey(g => g.HolderId);
        modelBuilder.Entity<Holder>().Navigation(h => h.Grips).AutoInclude();
        modelBuilder.Entity<Pin>().HasMany(p => p.Tacks).WithOne().HasForeignKey(t => t.PinId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Anchor>().HasMany(a => a.Chains).WithOne().HasForeignKey(c => c.AnchorId).OnDelete(DeleteBehavior.ClientNoAction);
    }
}

/// <summary>Counts the saves of the host context.</summary>
internal sealed class SaveCounter : SaveChangesInterceptor
{
    private int _saves;

    public int Saves => Volatile.Read(ref _saves);

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _saves);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}

/// <summary>Counts the calls of the handler of <see cref="Handled"/>.</summary>
internal sealed class HandlerCalls
{
    public int Count;

    /// <summary>The next result of the handler (null: a success).</summary>
    public AdminEntityResult? Next;
}

/// <summary>A handler that only counts and returns <see cref="HandlerCalls.Next"/>.</summary>
internal sealed class HandledHandler(HandlerCalls calls) : IAdminEntityHandler<Handled>
{
    public const string ConflictMarker = "HANDLER-CONFLICT-MARKER";

    public Task<AdminEntityResult> CreateAsync(AdminEntityChange<Handled> change, CancellationToken cancellationToken) => Run();

    public Task<AdminEntityResult> UpdateAsync(AdminEntityChange<Handled> change, CancellationToken cancellationToken) => Run();

    public Task<AdminEntityResult> DeleteAsync(AdminEntityChange<Handled> change, CancellationToken cancellationToken) => Run();

    private Task<AdminEntityResult> Run()
    {
        Interlocked.Increment(ref calls.Count);
        return Task.FromResult(calls.Next ?? AdminEntityResult.Success("1"));
    }
}

/// <summary>A switch of the base scope of <see cref="Scoped"/>: the scope reads Zone instead of Region.</summary>
internal static class ScopeSwitch
{
    public static volatile bool UseZone;
}

/// <summary>The registrations, the host and the calls of the write tool tests.</summary>
internal static class WriteWorld
{
    public const string RuleMarker = "HOST-RULE-MARKER";
    public const string ActionMarker = "HOST-ACTION-MARKER";
    public const string FlagAction = "entities.items.flag";
    public const string TouchAction = "entities.items.touch";

    /// <summary>The runs of the bulk host action.</summary>
    public static int Touches;

    /// <summary>The entities of the host tests (the start passes with <see cref="Options"/>). <paramref name="farOwners"/>: the owners are registered on <see cref="FarDb"/>.</summary>
    public static AdminKitBuilder AddWriteWorld(this AdminKitBuilder kit, bool farOwners = false) => kit
        .AddEntity<WriteDb, Item>("items", e =>
        {
            e.DisplayName = "Items";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;

            // A create needs a session inside the MFA window: the tests of create_row use the MFA token.
            e.Permission(AdminEntityOperations.Create, AdminBuiltInRoles.Admin, sensitive: true);
            e.Title(i => i.Name);
            e.Column(i => i.Name);
            e.Column(i => i.Sku);
            e.Field(i => i.Name).MaxLength(40).Required();
            // A select with an async source (with a none option) and a select that allows only part of an enum.
            e.Field(i => i.Sku).Options(SkuOptionsAsync).NoneOption("No SKU");
            e.Field(i => i.Count).Range(0, 100);
            e.Field(i => i.Code).Pattern("^[A-Z]{3}$", RuleMarker);
            e.Field(i => i.Price);
            e.Field(i => i.Kind).Option(ItemKind.Plain, "Plain item");
            e.Field(i => i.At);
            e.Field(i => i.Secret).Sensitive();
            e.Field(i => i.TenantId);
            e.Field(i => i.OwnerId).NoReference();
            e.Field(i => i.CategoryId);
            e.Field(i => i.ShelfId);
            e.Field(i => i.HiddenId);
            e.Field(i => i.LotA);
            e.Field(i => i.CategoryCode);
            e.Field(i => i.Address!.City);
            e.Field("shout", i => i.Name, (i, v) => i.Secret = v);
            e.Field("label", i => i.Name + "!");
            e.Field(i => i.Version);
            e.Validate((i, v) =>
            {
                if (i.Name == "bad")
                {
                    v.Add("name", RuleMarker);
                }

                if (i.Name == "row-bad")
                {
                    v.Add(string.Empty, RuleMarker);
                }
            });
            e.AddAction(new AdminActionDefinition<AdminEntityRef>
            {
                Id = FlagAction,
                Title = "Flag",
                Permission = "entities.items.update",
                Scope = AdminActionScope.Row,
                RunAsync = (_, _) => Task.FromResult(AdminActionResult.Failure(ActionMarker + " Password=hunter2")),
            });
            e.AddAction(new AdminActionDefinition<AdminEntityRef>
            {
                Id = TouchAction,
                Title = "Touch",
                Permission = "entities.items.update",
                Scope = AdminActionScope.Bulk,
                RunAsync = (_, _) =>
                {
                    Interlocked.Increment(ref Touches);
                    return Task.FromResult(AdminActionResult.Success());
                },
            });
        })
        .AddOwners(farOwners)
        .AddEntity<WriteDb, Category>("categories", e =>
        {
            e.DisplayName = "Categories";
            e.Title(c => c.Name);
            e.Column(c => c.Name);
        })
        .AddEntity<WriteDb, Shelf>("shelves", e =>
        {
            e.DisplayName = "Shelves";
            e.Column(s => s.Label);
            e.Query(q => q.Where(s => s.Public));
        })
        .AddEntity<WriteDb, Hidden>("hiddens", e =>
        {
            e.DisplayName = "Hidden";
            e.Column(h => h.Label);
        })
        .AddEntity<WriteDb, Parent>("parents", e =>
        {
            e.DisplayName = "Parents";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Title(p => p.Name);
            e.Column(p => p.Name);
        })
        .AddEntity<WriteDb, Bin>("bins", e =>
        {
            e.DisplayName = "Bins";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Title(b => b.Name);
            e.Column(b => b.Name);
            e.SoftDelete(b => b.DeletedAt, WriteDb.NotDeleted);
        })
        .AddEntity<WriteDb, Handled>("handled", e =>
        {
            e.DisplayName = "Handled";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
            e.Column(h => h.Name);
            e.Field(h => h.Name);
            e.UseHandler<HandledHandler>();
        })
        .AddEntity<WriteDb, Scoped>("scoped", e =>
        {
            e.DisplayName = "Scoped";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(s => s.Name);
            e.Field(s => s.Name);
            e.Field(s => s.Region);
            e.Field(s => s.Zone);
            e.Query(q => ScopeSwitch.UseZone ? q.Where(s => s.Zone == "a") : q.Where(s => s.Region == "eu"));
        });

    private static AdminKitBuilder AddOwners(this AdminKitBuilder kit, bool far)
    {
        static void Owners(AdminEntityOptions<Owner> e)
        {
            e.DisplayName = "Owners";
            e.Title(o => o.Name);
            e.Column(o => o.Name);
        }

        return far ? kit.AddEntity<FarDb, Owner>("owners", Owners) : kit.AddEntity<WriteDb, Owner>("owners", Owners);
    }

    /// <summary>
    /// The hard-delete entities with optional dependents (and the parents with an Include): <c>keepers</c> (ClientSetNull,
    /// Include in the base scope), <c>holders</c> (ClientSetNull, AutoInclude), <c>pins</c> (Restrict), <c>anchors</c>
    /// (ClientNoAction, Include) and <c>parents_included</c> (a required Restrict dependent, Include).
    /// </summary>
    public static void AddDeleteBehaviors(AdminKitBuilder kit) => kit
        .AddEntity<WriteDb, Keeper>("keepers", e =>
        {
            e.DisplayName = "Keepers";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Column(k => k.Name);
            e.Query(q => q.Include(k => k.Kids));
        })
        .AddEntity<WriteDb, Holder>("holders", e =>
        {
            e.DisplayName = "Holders";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Column(h => h.Name);
        })
        .AddEntity<WriteDb, Pin>("pins", e =>
        {
            e.DisplayName = "Pins";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Column(p => p.Name);
        })
        .AddEntity<WriteDb, Anchor>("anchors", e =>
        {
            e.DisplayName = "Anchors";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Title(a => a.Name);
            e.Column(a => a.Name);
            e.Query(q => q.Include(a => a.Chains));
        })
        .AddEntity<WriteDb, Parent>("parents_included", e =>
        {
            e.DisplayName = "Parents included";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Title(p => p.Name);
            e.Column(p => p.Name);
            e.Query(q => q.Include(p => p.Children));
        });

    /// <summary>The MCP options of the host tests.</summary>
    public static void Options(AdminMcpOptions m)
    {
        m.RateLimits.CallsPerMinute = 1_000;
        m.RateLimits.WriteCallsPerMinute = 1_000;
        m.ExcludeEntity("hiddens");
        m.Entity("items", e => e.AllowCreate().AllowUpdate().RevealSensitive().AllowActions(FlagAction, TouchAction));
        m.Entity("parents", e => e.AllowActions("entities.parents.delete"));
        m.Entity("bins", e => e.AllowActions("entities.bins.delete", "entities.bins.restore"));
        m.Entity("handled", e => e.AllowCreate().AllowUpdate().TrustHandler());
        m.Entity("scoped", e => e.AllowUpdate());
    }

    /// <summary>The calls of the SKU option source, and a switch that makes it fail.</summary>
    public sealed class SkuSource
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public bool Fail { get; set; }

        public void Called() => Interlocked.Increment(ref _calls);
    }

    /// <summary>The options of the SKU field: an async source that reads a service of its scope and no database.</summary>
    public static async Task<IEnumerable<AdminEntityOption<string?>>> SkuOptionsAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var source = services.GetRequiredService<SkuSource>();
        source.Called();
        return source.Fail ? throw new InvalidOperationException("the SKU list is down") : [new("L-1", "Lamp SKU"), new("L-2", "Second SKU")];
    }

    /// <summary>Starts the host and adds the rows.</summary>
    public static async Task<McpHost> StartAsync(Action<AdminMcpOptions>? mcp = null, Action<IServiceCollection>? services = null, Action<AdminKitBuilder>? admin = null)
    {
        var connection = TokenWorld.NewConnection();
        var counter = new SaveCounter();
        var host = await McpHost.StartAsync(
            admin: k =>
            {
                k.AddWriteWorld();
                admin?.Invoke(k);
            },
            mcp: m =>
            {
                Options(m);
                mcp?.Invoke(m);
            },
            services: s =>
            {
                s.AddSingleton<TimeProvider>(new ManualTime(StoreHost.Start));
                s.AddScoped<Tokens.IMcpTokenCheck, PassingCheck>();
                s.AddSingleton(counter);
                s.AddSingleton<HandlerCalls>();
                s.AddSingleton<SkuSource>();
                s.AddDbContext<WriteDb>(o => o.UseSqlite(connection).AddInterceptors(counter));
                services?.Invoke(s);
            });
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WriteDb>();
        await db.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>().CreateTablesAsync();
        db.Owners.AddRange(new Owner { Id = 1, Name = "Ada", TenantId = 1 }, new Owner { Id = 2, Name = "Other tenant", TenantId = 2 });
        db.Categories.AddRange(new Category { Id = 1, Name = "Tools", Code = "T", TenantId = 1 }, new Category { Id = 2, Name = "Other", Code = "O", TenantId = 2 });
        db.Shelves.AddRange(new Shelf { Id = 1, Label = "Front", Public = true }, new Shelf { Id = 2, Label = "Back", Public = false });
        db.Hiddens.Add(new Hidden { Id = 1, Label = "h" });
        db.Items.AddRange(
            new Item { Id = 1, Name = "Lamp", Sku = "L-1", Count = 1, Price = 10, Version = 5, TenantId = 1 },
            new Item { Id = 2, Name = "Other tenant item", Count = 1, Version = 5, TenantId = 2 });
        db.Parents.AddRange(new Parent { Id = 1, Name = "Busy", Children = [new Child { Id = 1 }] }, new Parent { Id = 2, Name = "Free" });
        db.Bins.AddRange(new Bin { Id = 1, Name = "Kept" }, new Bin { Id = 2, Name = "Gone", DeletedAt = StoreHost.Start });
        db.Handled.Add(new Handled { Id = 1, Name = "h", Version = 3 });
        db.Scoped.Add(new Scoped { Id = 1, Name = "s", Version = 4 });
        db.Set<Anchor>().Add(new Anchor { Id = 1, Name = "Anchor", Chains = [new Chain { Id = 1 }] });
        await db.SaveChangesAsync();
        return host;
    }

    /// <summary>The saves of the host context since the start (the seed is one save).</summary>
    public static int Saves(McpHost host) => host.Services.GetRequiredService<SaveCounter>().Saves;

    /// <summary>Reads a row of the host context, without the query filters.</summary>
    public static async Task<T?> RowAsync<T>(McpHost host, int id)
        where T : class
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WriteDb>();
        return await db.Set<T>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(e => EF.Property<int>(e, "Id") == id);
    }

    /// <summary>The number of rows of a type, without the query filters.</summary>
    public static async Task<int> CountAsync<T>(McpHost host)
        where T : class
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WriteDb>().Set<T>().IgnoreQueryFilters().CountAsync();
    }

    /// <summary>The version text of a row through get_row.</summary>
    public static async Task<string> VersionAsync(McpClient client, string entity, string id) =>
        (await StoreHost.DataAsync(client, "get_row", new() { ["entity"] = entity, ["id"] = id })).GetProperty("version").GetString()!;

    public static Task<(CallToolResult Result, JsonElement Json)> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) =>
        TestTools.CallAsync(client, tool, args);

    /// <summary>The arguments of a create.</summary>
    public static Dictionary<string, object?> Create(string entity, Dictionary<string, object?> values, bool confirm = true, string reason = "agent change") =>
        new() { ["entity"] = entity, ["values"] = values, ["reason"] = reason, ["confirm"] = confirm };

    /// <summary>The arguments of an update.</summary>
    public static Dictionary<string, object?> Update(string entity, string id, Dictionary<string, object?> changes, string version, bool confirm = true, string reason = "agent change") =>
        new() { ["entity"] = entity, ["id"] = id, ["changes"] = changes, ["version"] = version, ["reason"] = reason, ["confirm"] = confirm };

    /// <summary>The arguments of an action.</summary>
    public static Dictionary<string, object?> Action(string entity, string action, string[] ids, bool confirm = true, string reason = "agent change") =>
        new() { ["entity"] = entity, ["action"] = action, ["ids"] = ids, ["reason"] = reason, ["confirm"] = confirm };

    /// <summary>
    /// The start validation of a host with the write world, its context and more registrations, with the MCP options of
    /// <paramref name="mcp"/> only; the MCP failures, or empty when the start passes.
    /// </summary>
    public static IReadOnlyList<string> Validate(Action<AdminMcpOptions> mcp, Action<AdminKitBuilder>? more = null)
    {
        using var provider = Provider(mcp, more, farOwners: false);
        try
        {
            _ = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AdminKitOptions>>().Value;
            return [];
        }
        catch (Microsoft.Extensions.Options.OptionsValidationException ex)
        {
            return [.. ex.Failures.Where(f => f.StartsWith("AddMcp", StringComparison.Ordinal))];
        }
    }

    /// <summary>The write view of an entity of a provider with the write world and more registrations (no start validation).</summary>
    public static AdminKit.Mcp.Pipeline.McpWriteView Writes(string key, Action<AdminKitBuilder>? more = null, bool farOwners = false, Action<AdminMcpOptions>? mcp = null)
    {
        using var provider = Provider(
            m =>
            {
                Options(m);
                mcp?.Invoke(m);
            },
            more,
            farOwners);
        var entity = provider.GetRequiredService<AdminEntityCatalog>().Find(key)!;
        return provider.GetRequiredService<AdminKit.Mcp.Pipeline.McpEntityExposure>().View(entity).Writes;
    }

    private static ServiceProvider Provider(Action<AdminMcpOptions> mcp, Action<AdminKitBuilder>? more, bool farOwners)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<WriteDb>(o => o.UseSqlite("Data Source=unused-write.db"));
        services.AddDbContext<FarDb>(o => o.UseSqlite("Data Source=unused-far.db"));
        var kit = services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddWriteWorld(farOwners);
        services.AddSingleton<HandlerCalls>();
        more?.Invoke(kit);
        kit.AddMcp(m =>
        {
            m.ExcludeEntity("hiddens");
            mcp(m);
        });
        return services.BuildServiceProvider();
    }

    /// <summary>The view of an entity in a host.</summary>
    public static AdminKit.Mcp.Pipeline.McpEntityView View(McpHost host, string key) =>
        host.Services.GetRequiredService<AdminKit.Mcp.Pipeline.McpEntityExposure>().View(host.Services.GetRequiredService<AdminEntityCatalog>().Find(key)!);
}
