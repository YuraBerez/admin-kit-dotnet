using System.Linq.Expressions;
using System.Text.Json;
using AdminKit.Entities;
using AdminKit.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Entities;

public sealed class AdminEntityValuesTests
{
    private static AdminEntityMember Member<T>(Expression<Func<ShopItem, T>> getter) => new("m", "M", getter, AdminEntityExpressions.MemberPath(getter));

    [Fact]
    public async Task Values_show_in_invariant_form_and_the_list_shortens_text_and_json()
    {
        await using var kit = EntityTestKit.Items(e => e.Column(p => p.Name));
        var values = kit.Services.GetRequiredService<AdminEntityValues>();
        var entity = kit.Catalog.Find("item")!;
        var json = Member(p => p.Attributes);
        json.Kind = AdminEntityKind.Json;

        Assert.Equal("—", values.Format(entity, Member(p => p.Name), null, list: true));
        Assert.Equal("***", values.Format(entity, Member(p => p.Name), AdminEntityValues.Masked, list: false));
        Assert.Equal(new string('a', 200) + "…", values.Format(entity, Member(p => p.Name), new string('a', 300), list: true));
        Assert.Equal(new string('a', 300), values.Format(entity, Member(p => p.Name), new string('a', 300), list: false));
        Assert.Equal("1234.5", values.Format(entity, Member(p => p.Price), 1234.5m, list: true));
        Assert.Equal("Active", values.Format(entity, Member(p => p.Status), ShopStatus.Active, list: true));
        Assert.Equal("2026-12-04 11:00", values.Format(entity, Member(p => p.UpdatedAt), new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.FromHours(1)), list: true));
        Assert.Equal("{…}", values.Format(entity, json, "{\"a\":1}", list: true));
        Assert.Equal("{\"a\":1}", values.Format(entity, json, "{\"a\":1}", list: false));
        Assert.Equal("[1,2]", values.Format(entity, json, JsonDocument.Parse("[1,2]"), list: false));
        Assert.Equal("48.137154, -11.500000", AdminEntityValues.Invariant(new AdminLatLng(48.137154, -11.5)));
        Assert.Equal("Yes", values.Format(entity, new AdminEntityMember("b", "B", (Expression<Func<ShopItem, bool>>)(p => p.Price > 0), null), true, list: true));
    }

    [Fact]
    public void Filter_text_parses_for_the_kind_and_bad_text_is_null()
    {
        Assert.Equal(ShopStatus.Active, AdminEntityValues.Parse(Member(p => p.Status), "Active"));
        Assert.Null(AdminEntityValues.Parse(Member(p => p.Status), "active"));
        Assert.Null(AdminEntityValues.Parse(Member(p => p.Status), "1"));
        Assert.Equal(12.5m, AdminEntityValues.Parse(Member(p => p.Price), " 12.5 "));
        Assert.Null(AdminEntityValues.Parse(Member(p => p.Price), "12,5"));
        Assert.Equal(-3, AdminEntityValues.Parse(Member(p => p.Id), "-3"));
        Assert.Null(AdminEntityValues.Parse(Member(p => p.Id), "99999999999"));
        Assert.Equal("x", AdminEntityValues.Parse(Member(p => p.Name), "x"));
        Assert.Null(AdminEntityValues.Parse(Member(p => p.Name), "   "));
        Assert.Null(AdminEntityValues.Parse(Member(p => p.Name), new string('x', 201)));
    }

    [Fact]
    public void A_date_is_the_start_of_the_day_or_its_end_for_the_upper_limit_in_utc()
    {
        var updated = Member(p => p.UpdatedAt);

        Assert.Equal(new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero), AdminEntityValues.Parse(updated, "2026-12-04"));
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero).AddTicks(-1), AdminEntityValues.Parse(updated, "2026-12-04", upper: true));
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 13, 30, 0, TimeSpan.Zero), AdminEntityValues.Parse(updated, "2026-12-04 13:30"));
        Assert.Null(AdminEntityValues.Parse(updated, "04.12.2026"));

        var local = new AdminEntityMember("d", "D", (Expression<Func<ShopItem, DateTime>>)(p => p.UpdatedAt.UtcDateTime), null) { LocalTimestamp = true };
        var utc = new AdminEntityMember("d", "D", (Expression<Func<ShopItem, DateTime>>)(p => p.UpdatedAt.UtcDateTime), null);
        Assert.Equal(DateTimeKind.Unspecified, ((DateTime)AdminEntityValues.Parse(local, "2026-12-04")!).Kind);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)AdminEntityValues.Parse(utc, "2026-12-04")!).Kind);
    }

    [Fact]
    public void The_like_pattern_escapes_the_wildcards_and_the_escape_character()
    {
        Assert.Equal(@"%100\% a\_b\\c%", AdminEntity<ShopDbContext, ShopItem>.LikePattern(@"100% a_b\c"));
    }

    [Fact]
    public void A_label_shows_through_the_strings_of_the_entity()
    {
        var services = new ServiceCollection().AddLogging().AddLocalization().AddSingleton(AdminKit.Tests.Modules.ModuleKit.Build()).AddSingleton<AdminModuleStrings>().AddSingleton<AdminEntityValues>().BuildServiceProvider();
        var options = new AdminEntityOptions<ShopItem> { DisplayName = "Items" };
        options.UseStrings<AdminKit.Tests.Resources.ShopStrings>();
        options.Column(p => p.Name);
        var entity = new AdminEntity<ShopDbContext, ShopItem>("item", options);

        var values = services.GetRequiredService<AdminEntityValues>();

        Assert.Equal("Not a key", values.Label(entity, "Not a key"));
        Assert.NotEqual("ModuleShop", values.Label(entity, "ModuleShop"));
    }
}
