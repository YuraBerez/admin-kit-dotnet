using AdminKit.StoreBilling.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MudBlazor;
using MudBlazor.Services;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>The edit forms of the catalog page (plan sections 6 and 12).</summary>
public sealed class CatalogEditPageTests : BunitContext, IAsyncLifetime
{
    private readonly FakeAuthorization _access = new("billing.read", "billing.catalog");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeAuditLog _audit = new();
    private readonly EditableStore _store = new();

    public CatalogEditPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton<IEntitlementCatalogStore>(_store);
        Services.AddSingleton<IEntitlementCatalogProvider>(_store);
        Services.AddSingleton<IAdminAuthorization>(_access);
        Services.AddSingleton<TimeProvider>(_time);
        Services.AddSingleton(BillingTestKit.Settings(TimeSpan.FromSeconds(5)));
        Services.AddSingleton<IAdminUnitOfWork>(new FakeUnitOfWork());
        Services.AddSingleton<IAdminAuditLog>(_audit);
        Services.AddSingleton<IAdminContext>(new FakeAdminContext());
        Services.AddScoped<BillingService>();
    }

    [Fact]
    public void With_billing_catalog_and_a_catalog_store_each_panel_and_row_has_edit_controls()
    {
        var page = RenderPage();

        Assert.Single(page.FindAll("[data-action='billing-add-product']"));
        Assert.Single(page.FindAll("[data-action='billing-add-entitlement']"));
        Assert.Single(page.FindAll("[data-action='billing-add-feature']"));
        Assert.Equal(7, page.FindAll("[data-action='billing-edit']").Count);
        Assert.Equal(7, page.FindAll("[data-action='billing-remove']").Count);
    }

    [Fact]
    public void A_feature_add_saves_shows_the_saved_text_and_the_new_row()
    {
        var page = RenderPage();
        page.Find("[data-action='billing-add-feature']").Click();

        Assert.Contains("This changes access for every user with a matching purchase.", page.Find(".adminkit-billing-warning").TextContent, StringComparison.Ordinal);
        page.Find(".adminkit-billing-input-key input").Input("export");
        page.Find(".adminkit-billing-input-name input").Input("Export");
        page.Find(".adminkit-billing-input-reason input").Input("ticket 4");
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.Contains("Saved. Other application instances use the change within the catalog cache time", page.Find(".adminkit-billing-notice").TextContent, StringComparison.Ordinal));
        Assert.Contains(page.FindAll(".adminkit-billing-feature"), r => r.GetAttribute("data-key") == "export");
        Assert.Empty(page.FindAll(".adminkit-billing-form"));
        Assert.DoesNotContain("v-7", page.Find(".adminkit-billing-version").TextContent, StringComparison.Ordinal);
        Assert.Equal("ticket 4", _audit.Entries[0].Entry.Reason);
    }

    [Fact]
    public void An_invalid_key_shows_a_field_error_and_saves_nothing()
    {
        var page = RenderPage();
        page.Find("[data-action='billing-add-feature']").Click();

        page.Find(".adminkit-billing-input-key input").Input("Export Data");
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        Assert.Contains("Use 1 to 64 lower-case letters", page.Find(".adminkit-billing-form").TextContent, StringComparison.Ordinal);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _store.Saves);
    }

    [Fact]
    public async Task A_product_add_with_an_entitlement_saves_the_tuple_with_empty_plan_as_any()
    {
        Render<MudPopoverProvider>();
        var page = RenderPage();
        page.Find("[data-action='billing-add-product']").Click();

        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.GooglePlay));
        page.Find(".adminkit-billing-input-product input").Input(" com.example.pro ");
        page.Find(".adminkit-billing-input-offer input").Input("intro");
        page.Find(".adminkit-billing-ref[data-ref=basic] input").Change(true);
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".adminkit-billing-notice")));
        var product = (await _store.GetCatalogAsync()).Products.Single(p => p.Product.ProductId == "com.example.pro");
        Assert.Equal(new ProductRef { Store = Store.GooglePlay, ProductId = "com.example.pro", OfferId = "intro" }, product.Product);
        Assert.Equal(["basic"], product.EntitlementKeys);
    }

    [Fact]
    public async Task Stripe_shows_Stripe_labels_and_no_offer_field_and_saves_the_product_and_price()
    {
        Render<MudPopoverProvider>();
        var page = RenderPage();
        page.Find("[data-action='billing-add-product']").Click();

        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.Stripe));

        Assert.Contains("Product ID (prod_", page.Find(".adminkit-billing-input-product").TextContent, StringComparison.Ordinal);
        Assert.Contains("Price ID (price_", page.Find(".adminkit-billing-input-plan").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-billing-input-offer"));
        page.Find(".adminkit-billing-input-product input").Input("prod_A");
        page.Find(".adminkit-billing-input-plan input").Input("price_M");
        page.Find(".adminkit-billing-ref[data-ref=basic] input").Change(true);
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".adminkit-billing-notice")));
        var product = (await _store.GetCatalogAsync()).Products.Single(p => p.Product.ProductId == "prod_A");
        Assert.Equal(new ProductRef { Store = Store.Stripe, ProductId = "prod_A", PlanId = "price_M", OfferId = null }, product.Product);
    }

    [Fact]
    public async Task A_Stripe_add_with_a_price_ID_as_product_ID_shows_the_hint_and_saves_nothing()
    {
        Render<MudPopoverProvider>();
        var page = RenderPage();
        page.Find("[data-action='billing-add-product']").Click();
        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.Stripe));

        page.Find(".adminkit-billing-input-product input").Input("price_M");
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        Assert.Contains("This is a price ID. Enter the product ID (prod_", page.Find(".adminkit-billing-form").TextContent, StringComparison.Ordinal);
        Assert.Equal(0, _store.Saves);
    }

    [Fact]
    public async Task A_switch_to_Stripe_clears_the_offer_so_the_add_is_not_refused()
    {
        Render<MudPopoverProvider>();
        var page = RenderPage();
        page.Find("[data-action='billing-add-product']").Click();
        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.GooglePlay));
        page.Find(".adminkit-billing-input-product input").Input("prod_A");
        page.Find(".adminkit-billing-input-offer input").Input("intro");

        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.Stripe));
        page.Find(".adminkit-billing-ref[data-ref=basic] input").Change(true);
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".adminkit-billing-notice")));
        Assert.Null((await _store.GetCatalogAsync()).Products.Single(p => p.Product.ProductId == "prod_A").Product.OfferId);
    }

    [Fact]
    public async Task Paddle_shows_the_price_ID_label_and_no_offer_field_and_saves_the_product_with_no_offer()
    {
        Render<MudPopoverProvider>();
        var page = RenderPage();
        page.Find("[data-action='billing-add-product']").Click();

        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.Paddle));

        Assert.Contains("Price ID (pri_", page.Find(".adminkit-billing-input-product").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-billing-input-offer"));
        page.Find(".adminkit-billing-input-product input").Input("pri_A");
        page.Find(".adminkit-billing-ref[data-ref=basic] input").Change(true);
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".adminkit-billing-notice")));
        var product = (await _store.GetCatalogAsync()).Products.Single(p => p.Product.ProductId == "pri_A");
        Assert.Equal(new ProductRef { Store = Store.Paddle, ProductId = "pri_A", OfferId = null }, product.Product);
    }

    [Fact]
    public async Task A_Paddle_add_with_a_wrong_prefix_shows_the_pri_hint_and_saves_nothing()
    {
        Render<MudPopoverProvider>();
        var page = RenderPage();
        page.Find("[data-action='billing-add-product']").Click();
        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.Paddle));

        page.Find(".adminkit-billing-input-product input").Input("txn_A");
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        Assert.Contains("Enter the Paddle price ID (pri_", page.Find(".adminkit-billing-form").TextContent, StringComparison.Ordinal);
        Assert.Equal(0, _store.Saves);
    }

    [Fact]
    public async Task A_switch_to_Paddle_clears_the_offer_so_the_add_is_not_refused()
    {
        Render<MudPopoverProvider>();
        var page = RenderPage();
        page.Find("[data-action='billing-add-product']").Click();
        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.GooglePlay));
        page.Find(".adminkit-billing-input-product input").Input("pri_A");
        page.Find(".adminkit-billing-input-offer input").Input("intro");

        await page.InvokeAsync(() => page.FindComponent<MudSelect<Store>>().Instance.ValueChanged.InvokeAsync(Store.Paddle));
        page.Find(".adminkit-billing-ref[data-ref=basic] input").Change(true);
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".adminkit-billing-notice")));
        Assert.Null((await _store.GetCatalogAsync()).Products.Single(p => p.Product.ProductId == "pri_A").Product.OfferId);
    }

    [Fact]
    public async Task An_entitlement_change_keeps_the_key_and_saves_the_features()
    {
        var page = RenderPage();
        Edit(page, ".adminkit-billing-entitlement", "basic");

        Assert.True(page.Find(".adminkit-billing-input-key input").HasAttribute("disabled"));
        Assert.Contains("grants of the old key then stop giving access", page.Find(".adminkit-billing-fixed").TextContent, StringComparison.Ordinal);
        page.Find(".adminkit-billing-ref[data-ref=offline_maps] input").Change(true);
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".adminkit-billing-notice")));
        Assert.Equal(["no_ads", "offline_maps"], (await _store.GetCatalogAsync()).Entitlements.Single(e => e.Key == "basic").FeatureKeys);
    }

    [Fact]
    public void A_product_change_keeps_the_tuple()
    {
        var page = RenderPage();
        page.FindAll(".adminkit-billing-product")[1].Closest("tr")!.QuerySelector("[data-action='billing-edit']")!.Click();

        Assert.True(page.Find(".adminkit-billing-input-product input").HasAttribute("disabled"));
        Assert.Equal("premium", page.Find(".adminkit-billing-input-product input").GetAttribute("value"));
        Assert.Equal("yearly", page.Find(".adminkit-billing-input-plan input").GetAttribute("value"));
        Assert.NotEmpty(page.FindAll(".adminkit-billing-fixed"));
    }

    [Fact]
    public void A_remove_of_a_referenced_feature_is_refused_with_the_references()
    {
        var page = RenderPage();
        Remove(page, ".adminkit-billing-feature", "no_ads");

        Assert.Contains("Used by entitlement premium, basic.", page.Find(".adminkit-billing-in-use").TextContent, StringComparison.Ordinal);
        Assert.True(page.Find(".adminkit-billing-remove-confirm .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
    }

    [Fact]
    public void A_remove_of_an_entitlement_warns_that_grants_stop_giving_access()
    {
        var page = RenderPage();
        Remove(page, ".adminkit-billing-entitlement", "premium");

        Assert.Contains("Manual grants and purchases of this entitlement stop giving access.", page.Find(".adminkit-billing-remove-warning").TextContent, StringComparison.Ordinal);
        Assert.Contains("Used by product com.example.premium.monthly, premium.", page.Find(".adminkit-billing-in-use").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_product_remove_removes_the_row()
    {
        var page = RenderPage();
        page.FindAll(".adminkit-billing-product")[2].Closest("tr")!.QuerySelector("[data-action='billing-remove']")!.Click();

        Assert.Contains("Remove prod_basic?", page.Find(".adminkit-billing-remove-confirm").TextContent, StringComparison.Ordinal);
        page.Find(".adminkit-billing-remove-confirm .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".adminkit-billing-product").Count));
    }

    [Fact]
    public async Task A_save_from_a_stale_version_shows_the_stale_text_and_loads_the_catalog_again()
    {
        var page = RenderPage();
        page.Find("[data-action='billing-add-feature']").Click();
        page.Find(".adminkit-billing-input-key input").Input("export");
        await _store.Inner.SaveCatalogAsync(BillingTestKit.Catalog(), "v-7");

        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.Contains("The catalog changed. It was loaded again; make your change again.", page.Find(".adminkit-billing-notice").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll(".adminkit-billing-form"));
        Assert.DoesNotContain("v-7", page.Find(".adminkit-billing-version").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain(page.FindAll(".adminkit-billing-feature"), r => r.GetAttribute("data-key") == "export");
        Assert.Equal((AdminAuditOutcome.Failed, "conflict"), (_audit.Entries[1].Outcome, _audit.Entries[1].Reason));
    }

    [Fact]
    public void A_duplicate_key_shows_an_error_in_the_form()
    {
        var page = RenderPage();
        page.Find("[data-action='billing-add-feature']").Click();
        page.Find(".adminkit-billing-input-key input").Input("no_ads");

        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.Contains("This key is already in the catalog.", page.Find(".adminkit-billing-form-error").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void A_denied_save_shows_the_permission_text()
    {
        var page = RenderPage();
        page.Find("[data-action='billing-add-feature']").Click();
        page.Find(".adminkit-billing-input-key input").Input("export");
        _access.Granted.Remove("billing.catalog");

        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.Contains("You do not have the permission to change the catalog.", page.Find(".adminkit-billing-form-error").TextContent, StringComparison.Ordinal));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public void A_failed_save_shows_an_error_and_keeps_the_form()
    {
        _store.Save = _ => Task.FromException<bool>(new InvalidOperationException("The catalog row is locked."));
        var page = RenderPage();
        page.Find("[data-action='billing-add-feature']").Click();
        page.Find(".adminkit-billing-input-key input").Input("export");

        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        page.WaitForAssertion(() => Assert.Contains("The change failed. Try again.", page.Find(".adminkit-billing-form-error").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("row is locked", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_timed_out_save_shows_that_the_change_may_have_happened()
    {
        _store.Save = _ => new TaskCompletionSource<bool>().Task;
        var page = RenderPage();
        page.Find("[data-action='billing-add-feature']").Click();
        page.Find(".adminkit-billing-input-key input").Input("export");
        page.Find(".adminkit-billing-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        _time.Advance(TimeSpan.FromSeconds(5));

        page.WaitForAssertion(() => Assert.Contains("The change did not finish in time. It may have happened; load the data again to check.", page.Find(".adminkit-billing-notice").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void Cancel_closes_the_form_without_a_save()
    {
        var page = RenderPage();
        page.Find("[data-action='billing-add-entitlement']").Click();
        Assert.NotEmpty(page.FindAll(".adminkit-billing-form"));
        Assert.True(page.Find("[data-action='billing-add-feature']").HasAttribute("disabled"));

        page.Find(".adminkit-form-actions .adminkit-button-quiet").Click();

        Assert.Empty(page.FindAll(".adminkit-billing-form"));
        Assert.Equal(0, _store.Saves);
    }

    [Fact]
    public void The_page_with_an_open_form_has_no_mud_spacing_classes_and_no_plain_mud_button()
    {
        var page = RenderPage();
        page.Find("[data-action='billing-add-feature']").Click();

        // Classes on the elements that the page writes (they have an adminkit- class), not on MudBlazor's own markup.
        var offenders = page.FindAll("[class]")
            .Where(e => e.ClassList.Any(c => c.StartsWith("adminkit-", StringComparison.Ordinal)))
            .SelectMany(e => e.ClassList)
            .Where(c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^(m|p)[atrblxy]?-\d$|^(d-(none|flex|sm-flex)|align-center|flex-wrap)$"))
            .Distinct();
        Assert.Empty(offenders);
        Assert.Empty(page.FindAll("button.mud-button-root:not(.mud-icon-button):not(.adminkit-button)"));
        Assert.Empty(page.FindAll(".mud-paper-outlined"));
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are only IAsyncDisposable.
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();

    private static void Edit(IRenderedComponent<CatalogPage> page, string rows, string key) =>
        page.FindAll(rows).Single(r => r.GetAttribute("data-key") == key).Closest("tr")!.QuerySelector("[data-action='billing-edit']")!.Click();

    private static void Remove(IRenderedComponent<CatalogPage> page, string rows, string key) =>
        page.FindAll(rows).Single(r => r.GetAttribute("data-key") == key).Closest("tr")!.QuerySelector("[data-action='billing-remove']")!.Click();

    private IRenderedComponent<CatalogPage> RenderPage()
    {
        var page = Render<CatalogPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-action='billing-add-feature']")));
        return page;
    }

    /// <summary>An in-memory catalog store (version <c>v-7</c>) whose save the test can replace.</summary>
    private sealed class EditableStore : IEntitlementCatalogStore
    {
        public InMemoryEntitlementCatalogStore Inner { get; } = new(BillingTestKit.Catalog());

        public int Saves { get; private set; }

        public Func<CancellationToken, Task<bool>>? Save { get; set; }

        public ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default) => Inner.GetCatalogAsync(ct);

        public Task<bool> SaveCatalogAsync(EntitlementCatalog catalog, string expectedVersion, CancellationToken ct = default)
        {
            Saves++;
            return Save is null ? Inner.SaveCatalogAsync(catalog, expectedVersion, ct) : Save(ct);
        }
    }
}
