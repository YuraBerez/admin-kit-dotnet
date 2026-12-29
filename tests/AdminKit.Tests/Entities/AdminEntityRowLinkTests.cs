using AdminKit.Entities;

namespace AdminKit.Tests.Entities;

/// <summary>The URL template of a row link: the registration check and the substitution of the ID.</summary>
public sealed class AdminEntityRowLinkTests
{
    [Theory]
    [InlineData("/admin/places/media?id={id}")]
    [InlineData("media?id={id}")]
    [InlineData("/admin/places/{id}/media")]
    [InlineData("../other/{id}#top")]
    public void A_relative_url_with_the_placeholder_is_valid(string template) =>
        Assert.Null(AdminEntityRowLink.Check(template));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/admin/media")]
    [InlineData("https://example.com/media?id={id}")]
    [InlineData("javascript:alert({id})")]
    [InlineData("mailto:a@example.com?subject={id}")]
    [InlineData("//example.com/media?id={id}")]
    [InlineData("\\\\example.com\\{id}")]
    [InlineData("/media?id={id}\n")]
    [InlineData("/media ?id={id}")]
    [InlineData("{id}:x")]
    public void A_template_without_the_placeholder_or_with_a_scheme_or_host_is_not_valid(string? template) =>
        Assert.NotNull(AdminEntityRowLink.Check(template));

    [Fact]
    public void The_options_throw_for_a_bad_template_and_keep_a_good_one()
    {
        var options = new AdminEntityOptions<ShopItem>();

        Assert.Throws<ArgumentException>(() => options.AddRowLink("Media", "https://example.com/{id}"));
        Assert.Throws<ArgumentException>(() => options.AddRowLink(" ", "/media?id={id}"));
        options.AddRowLink("Media", "/media?id={id}", permission: " ");

        var link = Assert.Single(options.RowLinks);
        Assert.Null(link.Permission);
    }

    [Theory]
    [InlineData("1", "/m?id=1")]
    [InlineData("a b&c=d", "/m?id=a%20b%26c%3Dd")]
    [InlineData("../x#y", "/m?id=..%2Fx%23y")]
    [InlineData("javascript:alert(1)", "/m?id=javascript%3Aalert%281%29")]
    public void The_id_is_url_encoded_when_it_replaces_the_placeholder(string id, string expected) =>
        Assert.Equal(expected, new AdminEntityRowLink("L", "/m?id={id}", null, null).Href(id));

    [Fact]
    public void An_id_cannot_turn_a_leading_placeholder_into_a_scheme_or_a_host()
    {
        var link = new AdminEntityRowLink("L", "{id}", null, null);

        Assert.Equal("https%3A%2F%2Fexample.com", link.Href("https://example.com"));
        Assert.Equal("%2F%2Fexample.com", link.Href("//example.com"));
    }

    [Fact]
    public void The_catalog_fails_for_a_row_link_permission_that_is_not_registered_and_passes_a_registered_one()
    {
        AdminEntity Entity(string permission)
        {
            var options = new AdminEntityOptions<ShopItem>();
            options.Column(p => p.Name);
            options.AddRowLink("Media", "/media?id={id}", permission: permission);
            return new AdminEntity<ShopDbContext, ShopItem>("item", options);
        }

        var bad = AdminEntityCatalog.Build([Entity("entities.item.typo")], [], null, ["entities.item.update"]);
        Assert.Contains(bad.Errors, e => e.Contains("the row link 'Media' needs the permission 'entities.item.typo', which is not registered. Register it with AddPermission in its module.", StringComparison.Ordinal));

        var good = AdminEntityCatalog.Build([Entity("entities.item.update")], [], null, ["entities.item.update"]);
        Assert.DoesNotContain(good.Errors, e => e.Contains("row link", StringComparison.Ordinal));
    }
}
