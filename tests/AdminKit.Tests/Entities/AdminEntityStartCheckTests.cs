using AdminKit.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Entities;

/// <summary>The start checks E1, E2, E3, E7 and E9 (docs/plans/entity-crud.md, section 11). All errors come in one exception.</summary>
public sealed class AdminEntityStartCheckTests
{
    [Fact]
    public async Task A_valid_registration_starts_and_a_jsonb_string_is_json()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Title(p => p.Name);
            e.Query(q => q.Where(p => p.Price > 0));
            e.Column(p => p.Name).Search().Sort();
            e.Column(p => p.Status).Filter();
            e.Column(p => p.Price).Sort().Filter(AdminFilterKind.Range);
            e.Column(p => p.Place.City).Search().Sort();
            e.Column(p => p.UpdatedAt).DefaultSort(descending: true).Filter();
            e.Field(p => p.Attributes);
            e.Field(p => p.Document);
            e.Field(p => p.Secret).Sensitive();
            e.Field("pair", p => new AdminLatLng((double)p.Price, 0));
            e.Children(p => p.Tags, c => c.Column(t => t.Text));
        });

        Assert.Empty(kit.StartErrors());
        var item = kit.Catalog.Find("item")!;
        Assert.Equal(AdminEntityKind.Json, item.Fields[0].Kind);
        Assert.Equal(AdminEntityKind.Json, item.Fields[1].Kind);
        Assert.Equal(AdminEntityKind.LatLng, item.Fields[3].Kind);
        Assert.Equal(AdminFilterKind.Contains, AdminEntityMember.DefaultFilter(AdminEntityKind.Text));
        Assert.Equal(AdminFilterKind.Range, item.Column("updated_at")!.FilterKind);
        Assert.Equal(AdminFilterKind.Exact, item.Column("status")!.FilterKind);
    }

    [Fact]
    public async Task E1_options_that_break_a_rule_are_reported_together()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.DisplayName = " ";
            e.Operations = AdminEntityOperations.Update;
            e.Timeout = TimeSpan.FromMinutes(6);
            e.Column(p => p.Name).DefaultSort();
            e.Column(p => p.Name).DefaultSort();
            e.Column("Bad-Key", p => p.Name);
            e.Field(p => p.Name).Label(string.Empty);
            e.Permission(AdminEntityOperations.Delete, AdminBuiltInRoles.Admin);
            e.Permission(AdminEntityOperations.Read | AdminEntityOperations.Update, AdminBuiltInRoles.Admin);
        });

        var errors = kit.StartErrors();

        Assert.Contains(errors, e => e.Contains("DisplayName is empty", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Operations must include Read", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Timeout is 00:06:00", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the column 'name' is registered twice", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("more than one column has DefaultSort", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the column key 'Bad-Key' is not valid", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the field 'name' has no label", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Permission(Delete) changes an operation that Operations does not enable", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("names more than one operation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E1_an_entity_needs_a_column()
    {
        await using var kit = EntityTestKit.Items(e => e.Field(p => p.Name));

        Assert.Contains(kit.StartErrors(), e => e.Contains("has no column", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E2_the_context_must_be_registered()
    {
        await using var kit = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopItem>("item", e => { e.DisplayName = "Items"; e.Column(p => p.Name); }), registerContext: false);

        Assert.Contains(kit.StartErrors(), e => e.Contains("is not registered. Register it with AddDbContext", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E2_a_context_factory_is_enough()
    {
        await using var kit = new EntityTestKit(
            b =>
            {
                b.Services.AddDbContextFactory<ShopDbContext>(o => o.UseNpgsql("Host=localhost"));
                b.AddEntity<ShopDbContext, ShopItem>("item", e => { e.DisplayName = "Items"; e.Column(p => p.Name); });
            },
            registerContext: false);

        Assert.Empty(kit.StartErrors());
    }

    [Fact]
    public async Task E2_the_entity_must_be_in_the_model_with_one_key()
    {
        await using var kit = new EntityTestKit(b => b
            .AddEntity<ShopDbContext, NotMapped>("other", e => { e.DisplayName = "Other"; e.Column(p => p.Id); })
            .AddEntity<ShopDbContext, ShopPlace>("place", e => { e.DisplayName = "Places"; e.Column(p => p.City); })
            .AddEntity<ShopDbContext, ShopPair>("pair", e => { e.DisplayName = "Pairs"; e.Column(p => p.A); }));

        var errors = kit.StartErrors();

        Assert.Contains(errors, e => e.Contains("Entity 'other'", StringComparison.Ordinal) && e.Contains("is not an entity type", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Entity 'place'", StringComparison.Ordinal) && e.Contains("is not an entity type", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Entity 'pair'", StringComparison.Ordinal) && e.Contains("Composite keys are not supported", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E3_members_must_be_mapped_properties_of_a_supported_kind_and_the_list_options_must_fit()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name).Filter(AdminFilterKind.Range);
            e.Column(p => p.Price).Search();
            e.Column(p => p.Attributes).Filter();
            e.Column(p => p.Ignored);
            e.Field(p => p.Blob);
            e.Field(p => p.Numbers);
            e.Column("upper", p => p.Name.Normalize()).Sort();
            e.Children(p => p.Tags, c => c.Column(t => t.Id));
            e.Children(p => p.Tags, c => { });
        });

        var errors = kit.StartErrors();

        Assert.Contains(errors, e => e.Contains("the column 'name' has the filter Range", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the column 'price' has Search()", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the column 'attributes' has the filter Default, which does not fit its kind Json", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the member 'ignored' is not a mapped property", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the member 'blob' has the type Byte[]", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the member 'numbers' has the type Int32[]", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the computed member 'upper' does not translate to SQL", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the children 'tags' are registered twice", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E3_a_children_navigation_must_be_a_collection_with_columns()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.Children(p => p.Numbers.Select(n => new ShopTag()), c => c.Column(t => t.Text));
        });

        Assert.Contains(kit.StartErrors(), e => e.Contains("is not a collection navigation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E7_an_unknown_menu_group_stops_the_start()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.MenuGroup = "nowhere";
            e.Column(p => p.Name);
        });

        Assert.Contains(kit.StartErrors(), e => e.Contains("MenuGroup 'nowhere' is not a registered menu group", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E9_a_sensitive_member_has_no_search_filter_or_sort_on_any_registration()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Sensitive(p => p.Secret);
            e.Sensitive(p => p.Place);
            e.Column(p => p.Name);
            e.Column(p => p.Secret).Search();
            e.Column(p => p.Place.City).Sort();
            e.Column("secret_upper", p => p.Secret!.ToUpperInvariant()).Filter();
        });

        var errors = kit.StartErrors();

        Assert.Contains(errors, e => e.Contains("the member 'secret' is sensitive and cannot have Search()", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the member 'place_city' is sensitive", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the member 'secret_upper' is sensitive", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E9_sensitive_on_one_registration_only_and_a_title_that_reads_a_sensitive_member_stop_the_start()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Title(p => p.Name + p.Secret);
            e.Column(p => p.Name);
            e.Column(p => p.Secret);
            e.Field(p => p.Secret).Sensitive();
        });

        var errors = kit.StartErrors();

        Assert.Contains(errors, e => e.Contains("the member 'secret' is Sensitive() on one registration and plain on another", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the title reads a sensitive member", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E9_sensitivity_belongs_to_the_member_and_covers_computed_members_that_read_it()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Sensitive(p => p.Secret);
            e.Column(p => p.Name);
            e.Column(p => p.Secret);
            e.Field(p => p.Secret);
            e.Field("secret_length", p => p.Secret!.Length);
        });

        Assert.Empty(kit.StartErrors());
        var item = kit.Catalog.Find("item")!;
        Assert.False(item.Columns[0].Sensitive);
        Assert.True(item.Columns[1].Sensitive);
        Assert.All(item.Fields, f => Assert.True(f.Sensitive));
    }
}
