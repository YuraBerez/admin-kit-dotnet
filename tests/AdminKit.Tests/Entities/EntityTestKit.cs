using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AdminKit.Entities;
using AdminKit.Tests.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Entities;

public enum ShopStatus
{
    Draft,
    Active,
}

public sealed class ShopItem
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public ShopStatus Status { get; set; }

    public decimal Price { get; set; }

    public string? Secret { get; set; }

    public string? Attributes { get; set; }

    public JsonDocument? Document { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public byte[]? Blob { get; set; }

    public int[] Numbers { get; set; } = [];

    public ShopPlace Place { get; set; } = new();

    public List<ShopTag> Tags { get; set; } = [];

    /// <summary>Not mapped.</summary>
    public string Ignored { get; set; } = string.Empty;

    public DateTime? DeletedAt { get; set; }

    [EmailAddress]
    public string? Contact { get; set; }

    public uint Version { get; set; }
}

/// <summary>An entity without a public parameterless constructor (E4) and with a key that the database does not generate.</summary>
public sealed class ShopFixed(string code)
{
    public string Code { get; set; } = code;

    public string Name { get; set; } = string.Empty;
}

/// <summary>A domain-style entity: private setters and a private constructor (written only through a handler).</summary>
public sealed class ShopLocked
{
    private ShopLocked()
    {
    }

    public int Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public uint Version { get; private set; }
}

public sealed class ShopPlace
{
    public string City { get; set; } = string.Empty;
}

public sealed class ShopTag
{
    public int Id { get; set; }

    public int ShopItemId { get; set; }

    public string Text { get; set; } = string.Empty;
}

public sealed class ShopPair
{
    public int A { get; set; }

    public int B { get; set; }
}

public sealed class NotMapped
{
    public int Id { get; set; }
}

public sealed class ShopDbContext(DbContextOptions<ShopDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ShopItem>(e =>
        {
            e.Property(x => x.Attributes).HasColumnType("jsonb");
            e.Property(x => x.Name).HasMaxLength(50);
            e.Property(x => x.Price).HasPrecision(6, 2);
            e.Property(x => x.Version).IsConcurrencyToken().ValueGeneratedOnAddOrUpdate();
            e.HasQueryFilter("SoftDelete", x => x.DeletedAt == null);
            e.Ignore(x => x.Ignored);
            e.OwnsOne(x => x.Place);
            e.HasMany(x => x.Tags).WithOne().HasForeignKey(t => t.ShopItemId);
        });
        modelBuilder.Entity<ShopPair>().HasKey(x => new { x.A, x.B });
        modelBuilder.Entity<ShopFixed>().HasKey(x => x.Code);
        modelBuilder.Entity<ShopLocked>().Property(x => x.Version).IsConcurrencyToken().ValueGeneratedOnAddOrUpdate();
    }
}

/// <summary>A container with AdminKit and entities over <see cref="ShopDbContext"/> (Npgsql without a connection: the model checks need no database).</summary>
internal sealed class EntityTestKit : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    public EntityTestKit(Action<AdminKitBuilder> configure, bool registerContext = true, Action<IServiceCollection>? configureServices = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        if (registerContext)
        {
            services.AddDbContext<ShopDbContext>(o => o.UseNpgsql("Host=localhost"));
        }

        configureServices?.Invoke(services);
        var builder = services.AddAdminKit(o =>
        {
            o.UsePostgreSql("Host=localhost");
            o.TotpIssuer = "Example Admin";
        });
        configure(builder);
        services.AddScoped<IAdminAuthorization>(_ => Authorization);
        _provider = services.BuildServiceProvider();
    }

    public FakeAuthorization Authorization { get; } = new();

    public IServiceProvider Services => _provider;

    public AdminEntityCatalog Catalog => _provider.GetRequiredService<AdminEntityCatalog>();

    /// <summary>Every start error (the options validation).</summary>
    public IReadOnlyList<string> StartErrors()
    {
        try
        {
            _ = _provider.GetRequiredService<IOptions<AdminKitOptions>>().Value;
            return [];
        }
        catch (OptionsValidationException ex)
        {
            return [.. ex.Failures];
        }
    }

    public static EntityTestKit Items(Action<AdminEntityOptions<ShopItem>> configure) =>
        new(b => b.AddEntity<ShopDbContext, ShopItem>("item", e =>
        {
            e.DisplayName = "Items";
            configure(e);
        }));

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
