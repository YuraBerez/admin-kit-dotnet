using AdminKit.Components;
using AdminKit.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Entities;

public sealed class DiscCategory
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Region { get; set; } = string.Empty;

    public string Code { get; set; } = string.Empty;
}

/// <summary>A registered entity without a title: a reference to it stays a key.</summary>
public sealed class DiscLabel
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

/// <summary>Not registered: a reference to it stays a key.</summary>
public sealed class DiscVendor
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

public sealed class DiscAddress
{
    public int CategoryId { get; set; }
}

public sealed class DiscProduct
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int CategoryId { get; set; }

    public int? ParentId { get; set; }

    public int LabelId { get; set; }

    public int VendorId { get; set; }

    public string Region { get; set; } = string.Empty;

    public string Code { get; set; } = string.Empty;

    public string OtherCode { get; set; } = string.Empty;

    public DiscAddress Address { get; set; } = new();
}

public sealed class DiscAlpha
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int? BetaId { get; set; }
}

public sealed class DiscBeta
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int? AlphaId { get; set; }
}

public sealed class DiscoveryDbContext(DbContextOptions<DiscoveryDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DiscCategory>().HasAlternateKey(c => new { c.Region, c.Code });
        modelBuilder.Entity<DiscLabel>();
        modelBuilder.Entity<DiscVendor>();
        modelBuilder.Entity<DiscProduct>(e =>
        {
            e.HasOne<DiscCategory>().WithMany().HasForeignKey(p => p.CategoryId);
            e.HasOne<DiscProduct>().WithMany().HasForeignKey(p => p.ParentId);
            e.HasOne<DiscLabel>().WithMany().HasForeignKey(p => p.LabelId);
            e.HasOne<DiscVendor>().WithMany().HasForeignKey(p => p.VendorId);

            // A composite foreign key to the alternate key of the category.
            e.HasOne<DiscCategory>().WithMany().HasForeignKey(p => new { p.Region, p.Code }).HasPrincipalKey(c => new { c.Region, c.Code });

            // A shadow foreign key: no property on the class, so no field.
            e.HasOne<DiscCategory>().WithMany().HasForeignKey("ShadowCategoryId");
            e.OwnsOne(p => p.Address, a => a.HasOne<DiscCategory>().WithMany().HasForeignKey(x => x.CategoryId));
        });
        modelBuilder.Entity<DiscAlpha>().HasOne<DiscBeta>().WithMany().HasForeignKey(a => a.BetaId);
        modelBuilder.Entity<DiscBeta>().HasOne<DiscAlpha>().WithMany().HasForeignKey(b => b.AlphaId);
    }
}

/// <summary>The implicit foreign key discovery: a reference is found for a plain one-column foreign key between registered entities and every other case is skipped without an error.</summary>
public sealed class AdminEntityDiscoveryTests
{
    private static async Task<(EntityTestKit Kit, AdminEntity Product)> StartAsync(Action<AdminEntityOptions<DiscProduct>>? category = null, Action<AdminEntityOptions<DiscProduct>>? configure = null)
    {
        var kit = new EntityTestKit(
            b =>
            {
                b.AddEntity<DiscoveryDbContext, DiscCategory>("category", e =>
                {
                    e.DisplayName = "Categories";
                    e.Title(c => c.Name);
                    e.Column(c => c.Name);
                });
                b.AddEntity<DiscoveryDbContext, DiscLabel>("label", e =>
                {
                    e.DisplayName = "Labels";
                    e.Column(c => c.Name);
                });
                b.AddEntity<DiscoveryDbContext, DiscProduct>("product", e =>
                {
                    e.DisplayName = "Products";
                    e.Title(p => p.Name);
                    e.Column(p => p.Name);
                    e.Field(p => p.Name);
                    (category ?? (x => x.Field(p => p.CategoryId)))(e);
                    e.Field(p => p.ParentId);
                    e.Field(p => p.LabelId);
                    e.Field(p => p.VendorId);
                    e.Field(p => p.Region);
                    e.Field(p => p.Code);
                    e.Field(p => p.OtherCode);
                    e.Field(p => p.Address.CategoryId);
                    configure?.Invoke(e);
                });
                b.AddEntity<DiscoveryDbContext, DiscAlpha>("alpha", e =>
                {
                    e.DisplayName = "Alphas";
                    e.Title(a => a.Name);
                    e.Column(a => a.Name);
                    e.Field(a => a.BetaId);
                });
                b.AddEntity<DiscoveryDbContext, DiscBeta>("beta", e =>
                {
                    e.DisplayName = "Betas";
                    e.Title(a => a.Name);
                    e.Column(a => a.Name);
                    e.Field(a => a.AlphaId);
                });
            },
            registerContext: false,
            configureServices: s => s.AddDbContext<DiscoveryDbContext>(o => o.UseNpgsql("Host=localhost")));
        Assert.Empty(kit.StartErrors());
        return (kit, kit.Catalog.Find("product")!);
    }

    [Fact]
    public async Task A_plain_one_column_foreign_key_between_registered_entities_gets_a_reference_with_the_title_and_the_target()
    {
        var (kit, product) = await StartAsync();
        await using (kit)
        {
            var reference = product.Field("category_id")!.Reference;

            Assert.NotNull(reference);
            Assert.Equal(typeof(DiscCategory), reference.TargetType);
            Assert.Same(kit.Catalog.Find("category"), reference.Target);
            Assert.Equal("Id", reference.PrincipalKey);

        }
    }

    [Fact]
    public async Task A_column_with_the_key_of_the_field_shares_its_reference()
    {
        var (kit, product) = await StartAsync(configure: e => e.Column(p => p.CategoryId));
        await using (kit)
        {
            Assert.Same(product.Field("category_id")!.Reference, product.Column("category_id")!.Reference);
        }
    }

    [Fact]
    public async Task NoReference_keeps_the_field_a_plain_key()
    {
        var (kit, product) = await StartAsync(e => e.Field(p => p.CategoryId).NoReference());
        await using (kit)
        {
            Assert.Null(product.Field("category_id")!.Reference);
        }
    }

    [Fact]
    public async Task An_explicit_reference_wins_over_the_discovery()
    {
        var (kit, product) = await StartAsync(e => e.Field(p => p.CategoryId).Reference<DiscCategory>(c => c.Code));
        await using (kit)
        {
            var reference = product.Field("category_id")!.Reference;
            Assert.NotNull(reference);
            Assert.Equal(typeof(DiscCategory), reference.TargetType);
            Assert.Same(kit.Catalog.Find("category"), reference.Target);
        }
    }

    [Fact]
    public async Task A_composite_foreign_key_is_skipped_without_an_error()
    {
        var (kit, product) = await StartAsync();
        await using (kit)
        {
            Assert.Null(product.Field("region")!.Reference);
            Assert.Null(product.Field("code")!.Reference);
        }
    }

    [Fact]
    public async Task A_shadow_foreign_key_has_no_field_and_adds_no_reference_or_error()
    {
        var (kit, product) = await StartAsync();
        await using (kit)
        {
            var model = kit.Services.GetRequiredService<DiscoveryDbContext>().Model.FindEntityType(typeof(DiscProduct))!;

            Assert.True(model.FindProperty("ShadowCategoryId")!.IsShadowProperty());
            Assert.DoesNotContain(product.Fields, f => f.Key.Contains("shadow", StringComparison.Ordinal));
            Assert.Empty(kit.StartErrors());
        }
    }

    [Fact]
    public async Task A_foreign_key_in_an_owned_type_is_skipped_without_an_error()
    {
        var (kit, product) = await StartAsync();
        await using (kit)
        {
            var owned = product.Fields.Single(f => f.Path is { Count: 2 });

            Assert.Null(owned.Reference);
        }
    }

    [Fact]
    public async Task A_foreign_key_to_an_unregistered_entity_or_to_one_without_a_title_is_skipped()
    {
        var (kit, product) = await StartAsync();
        await using (kit)
        {
            Assert.Null(product.Field("vendor_id")!.Reference);
            Assert.Null(product.Field("label_id")!.Reference);
        }
    }

    [Fact]
    public async Task A_self_reference_works_with_one_level_and_no_recursion()
    {
        var (kit, product) = await StartAsync();
        await using (kit)
        {
            var reference = product.Field("parent_id")!.Reference;

            Assert.NotNull(reference);
            Assert.Same(product, reference.Target);
        }
    }

    [Fact]
    public async Task A_cycle_between_two_entities_gives_each_a_reference()
    {
        var (kit, _) = await StartAsync();
        await using (kit)
        {
            Assert.Same(kit.Catalog.Find("beta"), kit.Catalog.Find("alpha")!.Field("beta_id")!.Reference!.Target);
            Assert.Same(kit.Catalog.Find("alpha"), kit.Catalog.Find("beta")!.Field("alpha_id")!.Reference!.Target);
        }
    }

    [Fact]
    public async Task The_start_check_runs_on_an_implicit_reference_too()
    {
        // A title that the database cannot translate is an E5 error also when the reference is implicit.
        await using var kit = new EntityTestKit(
            b =>
            {
                b.AddEntity<DiscoveryDbContext, DiscCategory>("category", e =>
                {
                    e.DisplayName = "Categories";
                    e.Title(c => string.Join("-", new[] { c.Name, c.Code }.Select(x => x.Trim())));
                    e.Column(c => c.Name);
                });
                b.AddEntity<DiscoveryDbContext, DiscProduct>("product", e =>
                {
                    e.DisplayName = "Products";
                    e.Column(p => p.Name);
                    e.Field(p => p.CategoryId);
                });
            },
            registerContext: false,
            configureServices: s => s.AddDbContext<DiscoveryDbContext>(o => o.UseNpgsql("Host=localhost")));

        Assert.Contains(kit.StartErrors(), e => e.Contains("category_id", StringComparison.Ordinal) && e.Contains("does not translate", StringComparison.Ordinal));
    }

    [Fact]
    public void The_new_public_types_have_no_MudBlazor_type_in_a_public_member()
    {
        var types = new[] { typeof(AdminEntityPicker), typeof(AdminEntityLink), typeof(AdminPickerRequest), typeof(AdminPickerPage), typeof(AdminPickerItem) };
        var offenders = new List<string>();
        foreach (var type in types)
        {
            foreach (var member in type.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
            {
                var used = member switch
                {
                    System.Reflection.PropertyInfo p => [p.PropertyType],
                    System.Reflection.MethodInfo m => [m.ReturnType, .. m.GetParameters().Select(x => x.ParameterType)],
                    System.Reflection.ConstructorInfo c => c.GetParameters().Select(x => x.ParameterType).ToArray(),
                    System.Reflection.FieldInfo f => [f.FieldType],
                    _ => Array.Empty<Type>(),
                };
                offenders.AddRange(used.SelectMany(Flatten).Where(t => t.Namespace?.StartsWith("MudBlazor", StringComparison.Ordinal) == true).Select(t => $"{type.Name}.{member.Name}: {t.Name}"));
            }
        }

        Assert.Empty(offenders);
    }

    private static IEnumerable<Type> Flatten(Type type) =>
        type.IsGenericType ? type.GetGenericArguments().SelectMany(Flatten).Append(type) : [type];
}
