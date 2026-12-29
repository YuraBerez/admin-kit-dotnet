using AdminKit.StoreBilling.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MudBlazor.Services;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>The catalog page: panels, read-only state, loading and errors (plan section 6).</summary>
public sealed class CatalogPageTests : BunitContext, IAsyncLifetime
{
    private readonly FakeCatalogSource _source = new();
    private readonly FakeAuthorization _access = new("billing.read", "billing.catalog");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));

    public CatalogPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton(_source);
        Services.AddScoped<FakeCatalogProvider>();
        Services.AddScoped<IEntitlementCatalogProvider>(sp => sp.GetRequiredService<FakeCatalogProvider>());
        Services.AddSingleton<IAdminAuthorization>(_access);
        Services.AddSingleton<TimeProvider>(_time);
        Services.AddSingleton(BillingTestKit.Settings(TimeSpan.FromSeconds(5)));
        Services.AddSingleton<IAdminUnitOfWork>(new FakeUnitOfWork());
        Services.AddSingleton<IAdminAuditLog>(new FakeAuditLog());
        Services.AddSingleton<IAdminContext>(new FakeAdminContext());
        Services.AddScoped<BillingService>();
    }

    // The table row (tr) of each cell that has the hook class.
    private static List<AngleSharp.Dom.IElement> Rows(IRenderedComponent<CatalogPage> page, string hook) =>
        [.. page.FindAll(hook).Select(e => e.Closest("tr")!)];

    [Fact]
    public void The_page_shows_the_version_and_the_three_panels()
    {
        var page = Render<CatalogPage>();

        page.WaitForAssertion(() => Assert.Contains("v-7", page.Find(".adminkit-billing-version").TextContent, StringComparison.Ordinal));
        var products = Rows(page, ".adminkit-billing-product");
        Assert.Equal(3, products.Count);
        Assert.Equal("premium", page.FindAll(".adminkit-billing-product")[1].GetAttribute("data-product"));
        Assert.Contains("AppStore", products[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("com.example.premium.monthly", products[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Premium monthly", products[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("yearly", products[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("trial", products[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("Stripe", products[2].TextContent, StringComparison.Ordinal);
        Assert.Contains("basic", products[2].TextContent, StringComparison.Ordinal);

        var entitlements = Rows(page, ".adminkit-billing-entitlement");
        Assert.Equal(["premium", "basic"], page.FindAll(".adminkit-billing-entitlement").Select(e => e.GetAttribute("data-key")));
        Assert.Equal("2", entitlements[0].QuerySelector(".adminkit-billing-product-count")!.TextContent.Trim());
        Assert.Contains("no_ads", entitlements[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("offline_maps", entitlements[0].TextContent, StringComparison.Ordinal);

        var features = Rows(page, ".adminkit-billing-feature");
        Assert.Equal(["no_ads", "offline_maps"], page.FindAll(".adminkit-billing-feature").Select(e => e.GetAttribute("data-key")));
        Assert.Equal("2", features[0].QuerySelector(".adminkit-billing-entitlement-count")!.TextContent.Trim());
        Assert.Equal("1", features[1].QuerySelector(".adminkit-billing-entitlement-count")!.TextContent.Trim());
    }

    [Fact]
    public void An_empty_plan_or_offer_shows_as_any()
    {
        var page = Render<CatalogPage>();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".adminkit-billing-product").Count));
        Assert.Equal(2, Rows(page, ".adminkit-billing-product")[0].QuerySelectorAll(".adminkit-billing-any").Length);
    }

    [Fact]
    public void Without_a_catalog_store_the_page_says_that_the_catalog_comes_from_the_code_and_has_no_edit_control_even_with_billing_catalog()
    {
        var page = Render<CatalogPage>();

        page.WaitForAssertion(() => Assert.Contains(
            "The catalog comes from the application code. Change it there.",
            page.Find(".adminkit-billing-readonly").TextContent,
            StringComparison.Ordinal));
        Assert.Empty(page.FindAll("button:not([data-action='billing-retry'])"));
    }

    [Fact]
    public void With_a_catalog_store_but_without_billing_catalog_there_is_no_read_only_text_and_no_edit_control()
    {
        _access.Granted.Remove("billing.catalog");
        Services.AddSingleton<IEntitlementCatalogStore>(new InMemoryEntitlementCatalogStore());

        var page = Render<CatalogPage>();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".adminkit-billing-product").Count));
        Assert.Empty(page.FindAll(".adminkit-billing-readonly"));
        Assert.Empty(page.FindAll("button:not([data-action='billing-retry'])"));
        Assert.Empty(page.FindAll("input"));
    }

    [Fact]
    public void The_page_shows_a_loading_state_until_the_catalog_arrives()
    {
        var pending = new TaskCompletionSource<EntitlementCatalog>();
        _source.Read = _ => pending.Task;

        var page = Render<CatalogPage>();

        Assert.NotEmpty(page.FindAll(".adminkit-state-loading"));
        pending.SetResult(BillingTestKit.Catalog());
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".adminkit-state-loading")));
        Assert.Equal(3, page.FindAll(".adminkit-billing-product").Count);
    }

    [Fact]
    public void An_empty_catalog_shows_an_empty_text_in_each_panel()
    {
        _source.Read = _ => Task.FromResult(EntitlementCatalog.Empty);

        var page = Render<CatalogPage>();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".adminkit-billing-empty").Count));
    }

    [Fact]
    public void A_failed_read_shows_an_error_and_a_retry_loads_again()
    {
        _source.Read = _ => Task.FromException<EntitlementCatalog>(new InvalidOperationException("The stored catalog cannot be read."));
        var page = Render<CatalogPage>();
        page.WaitForAssertion(() => Assert.Contains("The billing data could not be loaded.", page.Find(".adminkit-billing-error").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("stored catalog", page.Markup, StringComparison.Ordinal);

        _source.Read = _ => Task.FromResult(BillingTestKit.Catalog());
        page.Find("[data-action='billing-retry']").Click();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".adminkit-billing-product").Count));
        Assert.Empty(page.FindAll(".adminkit-billing-error"));
    }

    [Fact]
    public void A_timed_out_read_shows_the_timeout_text()
    {
        var never = new TaskCompletionSource<EntitlementCatalog>();
        _source.Read = _ => never.Task;
        var page = Render<CatalogPage>();

        _time.Advance(TimeSpan.FromSeconds(5));

        page.WaitForAssertion(() => Assert.Contains("The billing data did not load in time.", page.Find(".adminkit-billing-error").TextContent, StringComparison.Ordinal));
        Assert.NotEmpty(page.FindAll("[data-action='billing-retry']"));
    }

    [Fact]
    public void A_denied_read_shows_the_access_text()
    {
        _access.Granted.Clear();

        var page = Render<CatalogPage>();

        page.WaitForAssertion(() => Assert.Contains("You do not have the permission to see the billing data.", page.Find(".adminkit-billing-error").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("[data-action='billing-retry']"));
        Assert.Empty(_source.Calls);
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are only IAsyncDisposable.
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}
