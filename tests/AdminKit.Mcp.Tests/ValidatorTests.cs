namespace AdminKit.Mcp.Tests;

public sealed class ValidatorTests
{
    [Fact]
    public void Supported_opt_ins_pass_the_start_validation()
    {
        var error = Shop.Validate(mcp => mcp
            .Entity("products", e => e.AllowCreate().AllowUpdate().RevealSensitive())
            .Entity("ledgers", e => e.AllowUpdate())
            .Entity("stamped", e => e.AllowUpdate())
            .Entity("archived", e => e.AllowActions("entities.archived.delete", "entities.archived.restore"))
            .ExcludeEntity("tagged"));

        Assert.Null(error);
    }

    [Fact]
    public void No_opt_ins_pass_the_start_validation() => Assert.Null(Shop.Validate(_ => { }));

    [Fact]
    public void Every_start_error_is_reported_in_one_exception()
    {
        var error = Shop.Validate(mcp =>
        {
            mcp.Entity("missing", e => e.AllowUpdate());
            mcp.ExcludeEntity("gone");
            mcp.Entity("products", e => e.AllowActions("products.unknown"));
            mcp.ExcludeEntity("products");
            mcp.Entity("archived", e => e.AllowCreate().AllowUpdate());
            mcp.Entity("stamped", e => e.RevealSensitive());
            mcp.Entity("notes", e => e.AllowUpdate());
            mcp.Entity("tagged", e => e.AllowUpdate());
            mcp.FeatureFlags.AllowWrites = true;
        });

        Assert.NotNull(error);
        var mcpErrors = error.Mcp;
        Assert.Collection(
            mcpErrors.Order(StringComparer.Ordinal),
            e => Assert.Contains("Entity(\"archived\"): AllowCreate() needs AdminEntityOperations.Create", e, StringComparison.Ordinal),
            e => Assert.Contains("Entity(\"archived\"): AllowUpdate() needs AdminEntityOperations.Update", e, StringComparison.Ordinal),
            e => Assert.Contains("Entity(\"missing\") names an entity that is not registered", e, StringComparison.Ordinal),
            e => Assert.Contains("Entity(\"notes\"): AllowUpdate() needs an EF concurrency token", e, StringComparison.Ordinal),
            e => Assert.Contains("Entity(\"products\") has opt-ins, but ExcludeEntity(\"products\")", e, StringComparison.Ordinal),
            e => Assert.Contains("Entity(\"products\"): AllowActions names the action 'products.unknown', which the entity does not have. The entity has: no actions.", e, StringComparison.Ordinal),
            e => Assert.Contains("Entity(\"stamped\"): RevealSensitive() needs AllowUpdate()", e, StringComparison.Ordinal),
            e => Assert.Contains("Entity(\"tagged\"): AllowUpdate() does not support the concurrency token type System.String", e, StringComparison.Ordinal),
            e => Assert.Contains("ExcludeEntity(\"gone\") names an entity that is not registered", e, StringComparison.Ordinal),
            e => Assert.Contains("FeatureFlags.AllowWrites is true, but the feature flags module is not added", e, StringComparison.Ordinal));
    }

    [Fact]
    public void An_action_of_another_entity_or_a_restore_without_soft_delete_is_unknown()
    {
        var error = Shop.Validate(mcp => mcp
            .Entity("archived", e => e.AllowActions("entities.products.delete"))
            .Entity("products", e => e.AllowActions("entities.products.delete", "entities.products.restore")));

        Assert.NotNull(error);
        Assert.Equal(3, error.Mcp.Count);
        Assert.Contains(error.Mcp, e => e.Contains("'entities.products.delete'", StringComparison.Ordinal) && e.Contains("Entity(\"archived\")", StringComparison.Ordinal) && e.Contains("The entity has: entities.archived.delete, entities.archived.restore.", StringComparison.Ordinal));
        Assert.Contains(error.Mcp, e => e.Contains("'entities.products.delete'", StringComparison.Ordinal) && e.Contains("Entity(\"products\")", StringComparison.Ordinal));
        Assert.Contains(error.Mcp, e => e.Contains("'entities.products.restore'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(uint))]
    [InlineData(typeof(byte[]))]
    [InlineData(typeof(int))]
    [InlineData(typeof(long))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(DateTime))]
    [InlineData(typeof(DateTimeOffset))]
    [InlineData(typeof(uint?))]
    [InlineData(typeof(long?))]
    [InlineData(typeof(Guid?))]
    [InlineData(typeof(DateTimeOffset?))]
    public void Each_supported_token_type_passes_also_as_nullable(Type type) =>
        Assert.True(AdminMcpOptionsValidator.IsSupportedToken(type));

    [Theory]
    [InlineData(typeof(string))]
    [InlineData(typeof(short))]
    [InlineData(typeof(ulong?))]
    [InlineData(typeof(decimal))]
    public void Other_token_types_fail(Type type) =>
        Assert.False(AdminMcpOptionsValidator.IsSupportedToken(type));

    [Fact]
    public void The_token_types_come_from_the_EF_model_of_the_host_context()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ShopDb>(o => Microsoft.EntityFrameworkCore.SqliteDbContextOptionsBuilderExtensions.UseSqlite(o, "Data Source=unused.db"));
        services.AddAdminKit(o => o.UseSqlite("Data Source=unused.db")).AddShop();
        using var provider = services.BuildServiceProvider();
        var catalog = provider.GetRequiredService<AdminKit.Entities.AdminEntityCatalog>();

        Assert.Equal([typeof(byte[])], catalog.Find("products")!.ConcurrencyTokenTypes(provider));
        Assert.Equal([typeof(long?)], catalog.Find("ledgers")!.ConcurrencyTokenTypes(provider));
        Assert.Empty(catalog.Find("notes")!.ConcurrencyTokenTypes(provider)!);
    }

    [Fact]
    public void Without_a_registered_context_the_token_types_are_null_and_only_the_entity_check_reports_it()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o => o.UseSqlite("Data Source=unused.db")).AddShop().AddMcp(m => m.Entity("ledgers", e => e.AllowUpdate()));
        using var provider = services.BuildServiceProvider();
        var catalog = provider.GetRequiredService<AdminKit.Entities.AdminEntityCatalog>();

        Assert.Null(catalog.Find("ledgers")!.ConcurrencyTokenTypes(provider));
        var error = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AdminKitOptions>>().Value);
        Assert.DoesNotContain(error.Failures, f => f.StartsWith("AddMcp", StringComparison.Ordinal));
        Assert.Contains(error.Failures, f => f.Contains("is not registered. Register it with AddDbContext", StringComparison.Ordinal));
    }
}
