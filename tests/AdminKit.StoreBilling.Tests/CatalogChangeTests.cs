using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>Catalog change building and its checks (plan sections 6 and 12).</summary>
public sealed class CatalogChangeTests
{
    private static readonly EntitlementCatalog Current = BillingTestKit.Catalog();

    [Fact]
    public void A_feature_add_change_and_remove_give_a_valid_catalog()
    {
        var added = Applied(Feature(CatalogChangeOp.Add, "export") with { DisplayName = "Export" });
        Assert.Equal(["no_ads", "offline_maps", "export"], added.Features.Select(f => f.Key));
        Assert.Equal("Export", added.Features[2].DisplayName);

        var changed = Applied(Feature(CatalogChangeOp.Change, "offline_maps") with { DisplayName = "Offline maps" });
        Assert.Equal("Offline maps", changed.Features[1].DisplayName);
        Assert.Equal(3, changed.Products.Count);

        var unused = EntitlementCatalog.Create([new FeatureDefinition("a"), new FeatureDefinition("b")], [], []);
        var (result, removed) = CatalogChanges.Apply(unused, Feature(CatalogChangeOp.Remove, "a"));
        Assert.Equal(CatalogSaveStatus.Saved, result.Status);
        Assert.Equal(["b"], removed!.Features.Select(f => f.Key));
    }

    [Fact]
    public void An_entitlement_add_change_and_remove_give_a_valid_catalog()
    {
        var added = Applied(Entitlement(CatalogChangeOp.Add, "pro", "no_ads", "offline_maps"));
        Assert.Equal(["no_ads", "offline_maps"], added.Entitlements[2].FeatureKeys);

        var changed = Applied(Entitlement(CatalogChangeOp.Change, "basic", "offline_maps") with { DisplayName = "Basic" });
        Assert.Equal(["offline_maps"], changed.Entitlements[1].FeatureKeys);
        Assert.Equal("Basic", changed.Entitlements[1].DisplayName);

        var unused = Applied(Entitlement(CatalogChangeOp.Add, "pro"));
        var (result, removed) = CatalogChanges.Apply(unused, Entitlement(CatalogChangeOp.Remove, "pro"));
        Assert.Equal(CatalogSaveStatus.Saved, result.Status);
        Assert.Equal(["premium", "basic"], removed!.Entitlements.Select(e => e.Key));
    }

    [Fact]
    public void A_product_add_change_and_remove_give_a_valid_catalog()
    {
        var added = Applied(Product(CatalogChangeOp.Add, Store.GooglePlay, "premium", "monthly", null, "basic"));
        Assert.Equal(4, added.Products.Count);
        Assert.Equal("monthly", added.Products[3].Product.PlanId);
        Assert.Null(added.Products[3].Product.OfferId);

        var changed = Applied(Product(CatalogChangeOp.Change, Store.Stripe, "prod_basic", "price_basic_monthly", null, "basic", "premium") with { DisplayName = "Web" });
        Assert.Equal(["basic", "premium"], changed.Products[2].EntitlementKeys);
        Assert.Equal("Web", changed.Products[2].DisplayName);

        var removed = Applied(Product(CatalogChangeOp.Remove, Store.GooglePlay, "premium", "yearly", "trial"));
        Assert.Equal(2, removed.Products.Count);
        Assert.DoesNotContain(removed.Products, p => p.Product.Store == Store.GooglePlay);
    }

    [Fact]
    public void An_empty_plan_offer_or_display_name_becomes_null_and_the_product_ID_is_trimmed()
    {
        var change = CatalogChanges.Normalize(Product(CatalogChangeOp.Add, Store.AppStore, "  com.example.pro  ", " ", "", "premium") with { DisplayName = "  " });

        Assert.Equal("com.example.pro", change.ProductId);
        Assert.Null(change.PlanId);
        Assert.Null(change.OfferId);
        Assert.Null(change.DisplayName);
        Assert.Equal("com.example.pro", Applied(change).Products[3].Product.ProductId);
    }

    [Theory]
    [InlineData("premium")]
    [InlineData("0pro")]
    [InlineData("a.b_c-d")]
    public void A_valid_key_passes(string key) =>
        Assert.Null(CatalogChanges.Check(Feature(CatalogChangeOp.Add, key), null));

    [Theory]
    [InlineData("")]
    [InlineData("Premium")]
    [InlineData("-pro")]
    [InlineData(".pro")]
    [InlineData("pro plus")]
    [InlineData("pró")]
    public void A_key_that_breaks_the_rule_is_refused(string key) =>
        Assert.Equal(CatalogInputError.Key, CatalogChanges.Check(Feature(CatalogChangeOp.Add, key), null));

    [Fact]
    public void Key_length_64_passes_and_65_is_refused()
    {
        Assert.Null(CatalogChanges.Check(Feature(CatalogChangeOp.Add, new string('a', 64)), null));
        Assert.Equal(CatalogInputError.Key, CatalogChanges.Check(Feature(CatalogChangeOp.Add, new string('a', 65)), null));
    }

    [Fact]
    public void Text_lengths_are_checked_after_a_trim()
    {
        var ok = Product(CatalogChangeOp.Add, Store.AppStore, " " + new string('p', 200) + " ", new string('l', 200), new string('o', 200)) with { DisplayName = new string('n', 200) };
        Assert.Null(CatalogChanges.Check(ok, " " + new string('r', 500) + " "));

        Assert.Equal(CatalogInputError.ProductId, CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.AppStore, "   ", null, null), null));
        Assert.Equal(CatalogInputError.ProductId, CatalogChanges.Check(ok with { ProductId = new string('p', 201) }, null));
        Assert.Equal(CatalogInputError.PlanId, CatalogChanges.Check(ok with { PlanId = new string('l', 201) }, null));
        Assert.Equal(CatalogInputError.OfferId, CatalogChanges.Check(ok with { OfferId = new string('o', 201) }, null));
        Assert.Equal(CatalogInputError.DisplayName, CatalogChanges.Check(ok with { DisplayName = new string('n', 201) }, null));
        Assert.Equal(CatalogInputError.Reason, CatalogChanges.Check(ok, new string('r', 501)));
    }

    [Fact]
    public void A_reference_twice_an_invalid_reference_or_a_feature_with_references_is_refused()
    {
        Assert.Equal(CatalogInputError.References, CatalogChanges.Check(Entitlement(CatalogChangeOp.Add, "pro", "no_ads", "no_ads"), null));
        Assert.Equal(CatalogInputError.References, CatalogChanges.Check(Entitlement(CatalogChangeOp.Add, "pro", "No Ads"), null));
        Assert.Equal(CatalogInputError.References, CatalogChanges.Check(Feature(CatalogChangeOp.Add, "x") with { References = ["premium"] }, null));
    }

    [Fact]
    public void The_product_tuple_is_unique_and_a_key_is_added_once()
    {
        Assert.Equal(CatalogSaveStatus.Duplicate, Result(Product(CatalogChangeOp.Add, Store.GooglePlay, "premium", "yearly", "trial")));
        Assert.Equal(CatalogSaveStatus.Duplicate, Result(Feature(CatalogChangeOp.Add, "no_ads")));
        Assert.Equal(CatalogSaveStatus.Duplicate, Result(Entitlement(CatalogChangeOp.Add, "premium")));

        // Another plan of the same product is another tuple.
        Assert.Equal(CatalogSaveStatus.Saved, Result(Product(CatalogChangeOp.Add, Store.GooglePlay, "premium", "yearly", null)));
    }

    [Fact]
    public void A_change_or_remove_of_a_missing_row_is_not_found()
    {
        Assert.Equal(CatalogSaveStatus.NotFound, Result(Feature(CatalogChangeOp.Change, "missing")));
        Assert.Equal(CatalogSaveStatus.NotFound, Result(Entitlement(CatalogChangeOp.Remove, "missing")));
        Assert.Equal(CatalogSaveStatus.NotFound, Result(Product(CatalogChangeOp.Change, Store.GooglePlay, "premium", "yearly", null)));
    }

    [Fact]
    public void A_remove_is_refused_while_a_reference_exists()
    {
        var feature = Apply(Feature(CatalogChangeOp.Remove, "no_ads"));
        Assert.Equal(CatalogSaveStatus.InUse, feature.Result.Status);
        Assert.Equal("premium, basic", feature.Result.Detail);
        Assert.Null(feature.Catalog);

        var entitlement = Apply(Entitlement(CatalogChangeOp.Remove, "premium"));
        Assert.Equal(CatalogSaveStatus.InUse, entitlement.Result.Status);
        Assert.Equal("com.example.premium.monthly, premium", entitlement.Result.Detail);
        Assert.Equal(["com.example.premium.monthly", "premium"], CatalogChanges.UsedBy(Current, CatalogItemKind.Entitlement, "premium"));
        Assert.Empty(CatalogChanges.UsedBy(Current, CatalogItemKind.Product, "premium"));
    }

    [Fact]
    public void A_reference_to_a_key_that_is_not_in_the_catalog_is_refused()
    {
        var result = Apply(Product(CatalogChangeOp.Add, Store.AppStore, "com.example.pro", null, null, "gone"));

        Assert.Equal(CatalogSaveStatus.UnknownReference, result.Result.Status);
        Assert.Equal("gone", result.Result.Detail);
        Assert.Equal(CatalogSaveStatus.UnknownReference, Result(Entitlement(CatalogChangeOp.Change, "basic", "gone")));
    }

    [Fact]
    public void A_catalog_that_StoreBilling_refuses_is_invalid_with_the_SDK_text()
    {
        // Not normalized: an empty plan ID reaches EntitlementCatalog.Create.
        var result = Apply(Product(CatalogChangeOp.Add, Store.AppStore, "com.example.pro", string.Empty, null));

        Assert.Equal(CatalogSaveStatus.Invalid, result.Result.Status);
        Assert.Contains("empty plan or offer ID", result.Result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void The_audit_shapes_hold_kind_op_and_the_row()
    {
        var change = CatalogChanges.Normalize(Product(CatalogChangeOp.Change, Store.GooglePlay, "premium", "yearly", "trial", "basic") with { DisplayName = "Yearly" });

        var before = System.Text.Json.JsonSerializer.Serialize(CatalogChanges.Shape(change, CatalogChanges.Find(Current, change)));
        var after = System.Text.Json.JsonSerializer.Serialize(CatalogChanges.Shape(change, CatalogChanges.After(change)));

        Assert.Equal("""{"kind":"product","op":"change","item":{"store":"GooglePlay","productId":"premium","planId":"yearly","offerId":"trial","displayName":null,"entitlements":["premium"]}}""", before);
        Assert.Equal("""{"kind":"product","op":"change","item":{"store":"GooglePlay","productId":"premium","planId":"yearly","offerId":"trial","displayName":"Yearly","entitlements":["basic"]}}""", after);
        Assert.Null(CatalogChanges.After(Feature(CatalogChangeOp.Remove, "no_ads")));
        Assert.Null(CatalogChanges.Find(Current, Feature(CatalogChangeOp.Add, "new")));
        Assert.Equal(
            """{"kind":"entitlement","op":"remove","item":{"key":"basic","displayName":null,"features":["no_ads"]}}""",
            System.Text.Json.JsonSerializer.Serialize(CatalogChanges.Shape(Entitlement(CatalogChangeOp.Remove, "basic"), CatalogChanges.Find(Current, Entitlement(CatalogChangeOp.Remove, "basic")))));
    }

    [Fact]
    public void A_Stripe_product_add_writes_the_product_and_the_price_with_no_offer()
    {
        var added = Applied(Product(CatalogChangeOp.Add, Store.Stripe, "prod_A", "price_M", null, "basic"));

        Assert.Equal(new ProductRef { Store = Store.Stripe, ProductId = "prod_A", PlanId = "price_M", OfferId = null }, added.Products[3].Product);
    }

    [Fact]
    public void A_Stripe_add_with_a_price_ID_as_the_product_ID_is_refused()
    {
        Assert.Equal(CatalogInputError.StripePriceAsProduct, CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Stripe, " price_M", null, null), null));
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.AppStore, "price_M", null, null), null));
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Stripe, "prod_A", "price_M", null), null));
    }

    [Fact]
    public void A_Stripe_add_with_an_offer_ID_is_refused()
    {
        Assert.Equal(CatalogInputError.StripeOffer, CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Stripe, "prod_A", null, "intro"), null));
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.GooglePlay, "premium", null, "intro"), null));
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Stripe, "prod_A", null, "  "), null));
    }

    [Fact]
    public void A_Paddle_add_needs_a_price_ID_as_the_product_ID()
    {
        Assert.Equal(CatalogInputError.PaddleNotPriceId, CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Paddle, "pro_A", null, null), null));
        Assert.Equal(CatalogInputError.PaddleNotPriceId, CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Paddle, "txn_A", null, null), null));
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Paddle, " pri_A", null, null), null));
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.AppStore, "pro_A", null, null), null));
    }

    [Fact]
    public void A_Paddle_add_with_an_offer_ID_is_refused()
    {
        Assert.Equal(CatalogInputError.PaddleOffer, CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Paddle, "pri_A", null, "intro"), null));
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Add, Store.Paddle, "pri_A", null, "  "), null));
    }

    [Fact]
    public void A_Paddle_row_with_another_product_ID_can_still_change_and_be_removed()
    {
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Change, Store.Paddle, "pro_old", null, null, "basic") with { DisplayName = "Old" }, null));
        Assert.Null(CatalogChanges.Check(Product(CatalogChangeOp.Remove, Store.Paddle, "pro_old", null, null), null));
    }

    [Fact]
    public void A_Stripe_row_with_a_price_ID_as_product_ID_can_still_change_and_be_removed()
    {
        var legacy = EntitlementCatalog.Create([new FeatureDefinition("f")], [new EntitlementDefinition("basic") { FeatureKeys = ["f"] }], [new ProductMapping(new ProductRef { Store = Store.Stripe, ProductId = "price_old" }) { EntitlementKeys = ["basic"] }]);
        var change = Product(CatalogChangeOp.Change, Store.Stripe, "price_old", null, null, "basic") with { DisplayName = "Old" };
        var remove = Product(CatalogChangeOp.Remove, Store.Stripe, "price_old", null, null);

        Assert.Null(CatalogChanges.Check(change, null));
        Assert.Null(CatalogChanges.Check(remove, null));
        Assert.Equal(CatalogSaveStatus.Saved, CatalogChanges.Apply(legacy, CatalogChanges.Normalize(change)).Result.Status);
        Assert.Equal(CatalogSaveStatus.Saved, CatalogChanges.Apply(legacy, CatalogChanges.Normalize(remove)).Result.Status);
    }

    private static CatalogChange Feature(CatalogChangeOp op, string key) => new(CatalogItemKind.Feature, op) { Key = key };

    private static CatalogChange Entitlement(CatalogChangeOp op, string key, params string[] features) =>
        new(CatalogItemKind.Entitlement, op) { Key = key, References = features };

    private static CatalogChange Product(CatalogChangeOp op, Store store, string productId, string? planId, string? offerId, params string[] entitlements) =>
        new(CatalogItemKind.Product, op) { Store = store, ProductId = productId, PlanId = planId, OfferId = offerId, References = entitlements };

    private static (CatalogSaveResult Result, EntitlementCatalog? Catalog) Apply(CatalogChange change) => CatalogChanges.Apply(Current, change);

    private static CatalogSaveStatus Result(CatalogChange change) => Apply(CatalogChanges.Normalize(change)).Result.Status;

    private static EntitlementCatalog Applied(CatalogChange change)
    {
        var (result, catalog) = Apply(CatalogChanges.Normalize(change));
        Assert.Equal(CatalogSaveStatus.Saved, result.Status);
        return catalog!;
    }
}
