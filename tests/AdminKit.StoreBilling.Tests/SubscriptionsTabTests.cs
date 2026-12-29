using AdminKit.StoreBilling.Tabs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MudBlazor.Services;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>The subscriptions tab (plan sections 6 and 12).</summary>
public sealed class SubscriptionsTabTests : BunitContext, IAsyncLifetime
{
    private static readonly AdminUserRef Ada = new("customer", "c-1");
    private static readonly EntitlementSubject AdaSubject = new("user", "c-1");

    private readonly FakeAuthorization _access = new("billing.read", "billing.grant");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeAuditLog _audit = new();
    private readonly InMemoryEntitlementStore _store = new();
    private readonly SwitchStore _switch;

    public SubscriptionsTabTests()
    {
        _switch = new SwitchStore(_store);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton<TimeProvider>(_time);
        Services.AddStoreBilling().AddEntitlements(e =>
        {
            e.AddFeature("no_ads").AddFeature("offline_maps")
                .AddEntitlement("premium", "no_ads", "offline_maps")
                .AddEntitlement("basic", "no_ads")
                .MapProduct(Store.Stripe, "prod_basic", "basic");
            e.UseInMemoryStore();
        });
        Services.AddSingleton<IEntitlementStore>(_switch);
        Services.AddSingleton<IAdminAuthorization>(_access);
        Services.AddSingleton(new AdminStoreBillingOptions { OperationTimeout = TimeSpan.FromSeconds(5) }.MapUserType("customer").Build());
        Services.AddSingleton<IAdminUnitOfWork>(new FakeUnitOfWork());
        Services.AddSingleton<IAdminAuditLog>(_audit);
        Services.AddSingleton<IAdminContext>(new FakeAdminContext());
        Services.AddScoped<BillingService>();
    }

    private DateTimeOffset Now => _time.GetUtcNow();

    [Fact]
    public void The_three_cards_show_their_empty_states()
    {
        var tab = Render();

        tab.WaitForAssertion(() => Assert.Equal(3, tab.FindAll(".adminkit-billing-empty").Count));
        Assert.Contains("This user has no access now.", tab.Find(".adminkit-billing-access").TextContent, StringComparison.Ordinal);
        Assert.Contains("This user has no store purchases.", tab.Find(".adminkit-billing-purchases").TextContent, StringComparison.Ordinal);
        Assert.Contains("This user has no manual grants.", tab.Find(".adminkit-billing-grants").TextContent, StringComparison.Ordinal);
    }

    // The table row (tr) of a hook cell.
    private static AngleSharp.Dom.IElement Tr(AngleSharp.Dom.IElement cell) => cell.Closest("tr")!;

    [Fact]
    public async Task The_cards_show_access_store_purchases_and_manual_grants()
    {
        await _store.AddManualGrantAsync(Manual("premium", Now.AddDays(-1), Now.AddDays(10)));
        await _store.AddManualGrantAsync(Manual("legacy", Now.AddDays(-1), null));
        await _store.UpsertStoreGrantAsync(StoreGrant("gp-token-abcdefghijklmnop-WXYZ", StoreEnvironment.Sandbox));

        var tab = Render();

        tab.WaitForAssertion(() => Assert.Single(tab.FindAll(".adminkit-billing-access-row")));
        Assert.Equal("premium", tab.Find(".adminkit-billing-access-row").GetAttribute("data-key"));
        var access = Tr(tab.Find(".adminkit-billing-access-row"));
        Assert.Contains("2026-12-15 12:00 UTC", access.TextContent, StringComparison.Ordinal);
        Assert.Contains("Manual grant", access.TextContent, StringComparison.Ordinal);
        Assert.Contains("Grants name entitlements that are not in the catalog: legacy", tab.Find(".adminkit-billing-unknown").TextContent, StringComparison.Ordinal);

        var purchase = Tr(tab.Find(".adminkit-billing-purchase"));
        Assert.Equal("Google Play purchase …WXYZ", purchase.QuerySelector(".adminkit-billing-store-key")!.TextContent.Trim());
        Assert.NotNull(purchase.QuerySelector(".adminkit-billing-purchase-sandbox"));
        Assert.DoesNotContain("gp-token-abcdefghijklmnop", tab.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("acct-0f3c9e", tab.Markup, StringComparison.Ordinal);
        Assert.Contains("premium / yearly", purchase.TextContent, StringComparison.Ordinal);

        Assert.Equal(2, tab.FindAll(".adminkit-billing-grant").Count);
    }

    [Fact]
    public async Task Stripe_subscription_and_one_time_purchase_show_product_price_state_and_the_full_key()
    {
        var items = new[] { new LineItem { ProductId = "prod_basic", PlanId = "price_basic_monthly" } };
        await _store.UpsertStoreGrantAsync(StoreGrant("sub_1Nabc123XYZ789", StoreEnvironment.Production) with { Store = Store.Stripe, Items = items });
        await _store.UpsertStoreGrantAsync(StoreGrant("pi_3Nxyz456ABC123", StoreEnvironment.Production) with
        {
            Store = Store.Stripe,
            Kind = GrantKind.Purchase,
            Items = items,
            SubscriptionStatus = null,
            PurchaseState = PurchaseState.Purchased,
            ExpiresAt = null,
            ObservedAt = Now.AddMinutes(-1),
        });

        var tab = Render();

        tab.WaitForAssertion(() => Assert.Equal(2, tab.FindAll(".adminkit-billing-purchase").Count));
        var rows = tab.FindAll(".adminkit-billing-purchase").Select(Tr).ToList();
        Assert.Equal(["sub_1Nabc123XYZ789", "pi_3Nxyz456ABC123"], rows.Select(r => r.QuerySelector(".adminkit-billing-store-key")!.TextContent.Trim()));
        Assert.All(rows, r => Assert.Contains("Stripe", r.TextContent, StringComparison.Ordinal));
        Assert.All(rows, r => Assert.Contains("prod_basic / price_basic_monthly", r.TextContent, StringComparison.Ordinal));
        Assert.Contains("Subscription", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Purchase", rows[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("Purchased", rows[1].TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("…", tab.Find(".adminkit-billing-purchases").TextContent, StringComparison.Ordinal);
        Assert.Equal("basic", tab.Find(".adminkit-billing-access-row").GetAttribute("data-key"));
    }

    [Fact]
    public async Task Revoke_shows_only_on_active_and_scheduled_grants()
    {
        await _store.AddManualGrantAsync(Manual("premium", Now.AddDays(-1), null) with { GrantedAt = Now.AddMinutes(-1) });
        await _store.AddManualGrantAsync(Manual("premium", Now.AddDays(2), null) with { GrantedAt = Now.AddMinutes(-2) });
        await _store.AddManualGrantAsync(Manual("premium", Now.AddDays(-3), Now.AddDays(-2)) with { GrantedAt = Now.AddMinutes(-3) });
        await _store.AddManualGrantAsync(Manual("premium", Now.AddDays(-1), null) with { GrantedAt = Now.AddMinutes(-4), RevokedAt = Now, RevokedBy = "admin:a-2", RevokeReason = "ticket 9" });

        var tab = Render();

        tab.WaitForAssertion(() => Assert.Equal(4, tab.FindAll(".adminkit-billing-grant").Count));
        var cells = tab.FindAll(".adminkit-billing-grant");
        var rows = cells.Select(Tr).ToList();
        Assert.Equal(["Active", "Scheduled", "Ended", "Revoked"], cells.Select(r => r.GetAttribute("data-state")));
        Assert.Equal([true, true, false, false], rows.Select(r => r.QuerySelector("[data-action='billing-revoke-open']") is not null));
        Assert.Contains("admin:a-2, 2026-12-05 12:00 UTC: ticket 9", rows[3].TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_billing_grant_there_is_no_grant_or_revoke_control()
    {
        _access.Granted.Remove("billing.grant");
        await _store.AddManualGrantAsync(Manual("premium", Now.AddDays(-1), null));

        var tab = Render();

        tab.WaitForAssertion(() => Assert.Single(tab.FindAll(".adminkit-billing-grant")));
        Assert.Empty(tab.FindAll("[data-action='billing-grant-open']"));
        Assert.Empty(tab.FindAll("[data-action='billing-revoke-open']"));
    }

    [Fact]
    public void A_grant_with_a_quick_end_choice_grants_reloads_and_audits()
    {
        var tab = Render();
        tab.WaitForAssertion(() => Assert.Single(tab.FindAll("[data-action='billing-grant-open']")));
        tab.Find("[data-action='billing-grant-open']").Click();

        tab.WaitForAssertion(() => Assert.Single(tab.FindAll(".adminkit-billing-input-entitlement")));
        SelectEntitlement(tab, "premium");
        tab.Find(".adminkit-billing-input-reason input").Input("ticket 4");
        tab.Find(".adminkit-billing-grant-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        tab.WaitForAssertion(() => Assert.Contains("Access granted.", tab.Find(".adminkit-billing-notice").TextContent, StringComparison.Ordinal));
        Assert.Empty(tab.FindAll(".adminkit-billing-grant-form"));
        Assert.Single(tab.FindAll(".adminkit-billing-grant"));
        Assert.Contains("2027-01-04 12:00 UTC", Tr(tab.Find(".adminkit-billing-access-row")).TextContent, StringComparison.Ordinal);
        Assert.Equal("ticket 4", _audit.Entries[0].Entry.Reason);
    }

    [Fact]
    public void A_grant_without_an_end_needs_the_confirmation()
    {
        var tab = OpenGrantForm();
        SelectEntitlement(tab, "basic");
        tab.FindComponents<MudBlazor.MudSelect<int>>()[0].InvokeAsync(() => tab.FindComponents<MudBlazor.MudSelect<int>>()[0].Instance.ValueChanged.InvokeAsync(0));
        tab.Find(".adminkit-billing-input-reason input").Input("ticket 5");

        tab.Find(".adminkit-billing-grant-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        Assert.Contains("Confirm that this access has no end.", tab.Find(".adminkit-billing-no-end-error").TextContent, StringComparison.Ordinal);
        Assert.Empty(_audit.Entries);

        tab.Find(".adminkit-billing-no-end-confirm input").Change(true);
        tab.Find(".adminkit-billing-grant-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        tab.WaitForAssertion(() => Assert.Contains("Access granted.", tab.Find(".adminkit-billing-notice").TextContent, StringComparison.Ordinal));
        Assert.Contains("No end", Tr(tab.Find(".adminkit-billing-access-row")).TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "2026-12-05 10:00", "ticket", "Use a time that is now or later")]
    [InlineData(null, "tomorrow", "ticket", "Use a time that is now or later")]
    [InlineData(null, "", "", "Write a reason of 1 to 500 characters.")]
    [InlineData("", "", "ticket", "Select an entitlement.")]
    public void Invalid_grant_input_shows_a_field_error_and_writes_nothing(string? entitlement, string start, string reason, string error)
    {
        var tab = OpenGrantForm();
        if (entitlement is null)
        {
            SelectEntitlement(tab, "premium");
        }

        tab.Find(".adminkit-billing-input-start input").Input(start);
        tab.Find(".adminkit-billing-input-reason input").Input(reason);
        tab.Find(".adminkit-billing-grant-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        Assert.Contains(error, tab.Find(".adminkit-billing-grant-form").TextContent, StringComparison.Ordinal);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public void An_end_date_before_the_start_shows_a_field_error()
    {
        var tab = OpenGrantForm();
        SelectEntitlement(tab, "premium");
        tab.FindComponents<MudBlazor.MudSelect<int>>()[0].InvokeAsync(() => tab.FindComponents<MudBlazor.MudSelect<int>>()[0].Instance.ValueChanged.InvokeAsync(-1));
        tab.Find(".adminkit-billing-input-start input").Input("2026-12-10 00:00");
        tab.Find(".adminkit-billing-input-end input").Input("2026-12-09 00:00");
        tab.Find(".adminkit-billing-input-reason input").Input("ticket");

        tab.Find(".adminkit-billing-grant-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        Assert.Contains("Use a time after the start", tab.Find(".adminkit-billing-grant-form").TextContent, StringComparison.Ordinal);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task A_revoke_needs_a_reason_then_revokes_and_reloads()
    {
        await _store.AddManualGrantAsync(Manual("premium", Now.AddDays(-1), null));
        var tab = Render();
        tab.WaitForAssertion(() => Assert.Single(tab.FindAll("[data-action='billing-revoke-open']")));
        tab.Find("[data-action='billing-revoke-open']").Click();

        Assert.Contains("Revoke the grant of premium?", tab.Find(".adminkit-billing-revoke-form").TextContent, StringComparison.Ordinal);
        tab.Find(".adminkit-billing-revoke-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();
        Assert.Contains("Write a reason of 1 to 500 characters.", tab.Find(".adminkit-billing-revoke-form").TextContent, StringComparison.Ordinal);
        Assert.Empty(_audit.Entries);

        tab.Find(".adminkit-billing-revoke-form .adminkit-billing-input-reason input").Input("ticket 8");
        tab.Find(".adminkit-billing-revoke-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

        tab.WaitForAssertion(() => Assert.Contains("The grant is revoked.", tab.Find(".adminkit-billing-notice").TextContent, StringComparison.Ordinal));
        Assert.Equal("Revoked", tab.Find(".adminkit-billing-grant").GetAttribute("data-state"));
        Assert.Empty(tab.FindAll(".adminkit-billing-access-row"));
    }

    [Fact]
    public void A_read_error_shows_in_its_card_with_a_retry_and_the_other_cards_load()
    {
        _switch.FailStoreGrants = true;

        var tab = Render();

        tab.WaitForAssertion(() => Assert.Single(tab.FindAll(".adminkit-billing-purchases .adminkit-billing-error")));
        Assert.Contains("The billing data could not be loaded.", tab.Find(".adminkit-billing-purchases").TextContent, StringComparison.Ordinal);
        Assert.Contains("This user has no access now.", tab.Find(".adminkit-billing-access").TextContent, StringComparison.Ordinal);
        Assert.Contains("This user has no manual grants.", tab.Find(".adminkit-billing-grants").TextContent, StringComparison.Ordinal);

        _switch.FailStoreGrants = false;
        tab.Find("[data-action='billing-retry']").Click();
        tab.WaitForAssertion(() => Assert.Contains("This user has no store purchases.", tab.Find(".adminkit-billing-purchases").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void A_card_shows_loading_until_its_read_answers()
    {
        _switch.Gate = new TaskCompletionSource();

        var tab = Render();

        tab.WaitForAssertion(() => Assert.NotNull(tab.Find(".adminkit-billing-purchases .adminkit-state-loading")));
        _switch.Gate.SetResult();
        tab.WaitForAssertion(() => Assert.Empty(tab.FindAll(".adminkit-state-loading")));
    }

    [Fact]
    public void A_grant_write_timeout_reloads_the_grants_and_says_it_may_have_happened()
    {
        var tab = OpenGrantForm();
        SelectEntitlement(tab, "premium");
        tab.Find(".adminkit-billing-input-reason input").Input("ticket 6");
        _switch.SlowAdd = new TaskCompletionSource();

        tab.Find(".adminkit-billing-grant-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();
        Assert.True(tab.Find(".adminkit-billing-grant-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));

        // The timeout timer starts when the call starts, after the permission check and the audit step. Advance
        // the fake clock only once the call hangs, or the timer would start after the jump and never fire.
        tab.WaitForState(() => _switch.SlowAddEntered, TimeSpan.FromSeconds(10));
        _time.Advance(TimeSpan.FromSeconds(5));

        // The grant happened: the reloaded list shows it before the form allows another submit.
        tab.WaitForAssertion(() => Assert.Contains("It may have happened", tab.Find(".adminkit-billing-grant-form").TextContent, StringComparison.Ordinal));
        Assert.Single(tab.FindAll(".adminkit-billing-grant"));
        Assert.False(tab.Find(".adminkit-billing-grant-form .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
        _switch.SlowAdd.SetResult();
    }

    [Fact]
    public void A_user_type_without_a_mapping_shows_the_not_set_up_text()
    {
        var tab = Render(new AdminUserRef("supplier", "s-1"));

        tab.WaitForAssertion(() => Assert.Equal(3, tab.FindAll(".adminkit-billing-not-mapped").Count));
        Assert.Contains("Subscriptions are not set up for this user type.", tab.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_tab_with_an_open_grant_form_has_no_mud_spacing_classes_and_no_plain_mud_button()
    {
        await _store.AddManualGrantAsync(Manual("premium", Now.AddDays(-1), null));
        var tab = Render();
        tab.WaitForAssertion(() => Assert.Single(tab.FindAll("[data-action='billing-grant-open']")));
        tab.Find("[data-action='billing-grant-open']").Click();
        tab.WaitForAssertion(() => Assert.Single(tab.FindAll(".adminkit-billing-input-entitlement")));

        // Classes on the elements that the page writes (they have an adminkit- class), not on MudBlazor's own markup.
        var offenders = tab.FindAll("[class]")
            .Where(e => e.ClassList.Any(c => c.StartsWith("adminkit-", StringComparison.Ordinal)))
            .SelectMany(e => e.ClassList)
            .Where(c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^(m|p)[atrblxy]?-\d$|^(d-(none|flex|sm-flex)|align-center|flex-wrap)$"))
            .Distinct();
        Assert.Empty(offenders);
        Assert.Empty(tab.FindAll("button.mud-button-root:not(.mud-icon-button):not(.adminkit-button)"));
        Assert.Empty(tab.FindAll(".mud-paper-outlined"));
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are only IAsyncDisposable.
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();

    private IRenderedComponent<SubscriptionsTab> Render(AdminUserRef? user = null)
    {
        Render<MudBlazor.MudPopoverProvider>();
        return Render<SubscriptionsTab>(p => p.Add(t => t.User, user ?? Ada));
    }

    private IRenderedComponent<SubscriptionsTab> OpenGrantForm()
    {
        var tab = Render();
        tab.WaitForAssertion(() => Assert.Single(tab.FindAll("[data-action='billing-grant-open']")));
        tab.Find("[data-action='billing-grant-open']").Click();
        tab.WaitForAssertion(() => Assert.Single(tab.FindAll(".adminkit-billing-input-entitlement")));
        return tab;
    }

    private static void SelectEntitlement(IRenderedComponent<SubscriptionsTab> tab, string key)
    {
        var select = tab.FindComponent<MudBlazor.MudSelect<string>>();
        select.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(key));
    }

    private ManualGrant Manual(string entitlement, DateTimeOffset starts, DateTimeOffset? ends) => new()
    {
        Id = Guid.NewGuid(),
        Subject = AdaSubject,
        EntitlementKey = entitlement,
        StartsAt = starts,
        EndsAt = ends,
        Reason = "seed",
        GrantedBy = "host",
        GrantedAt = Now,
    };

    private StoreGrant StoreGrant(string key, StoreEnvironment environment) => new()
    {
        Store = Store.GooglePlay,
        Environment = environment,
        Kind = GrantKind.Subscription,
        StoreKey = key,
        Subject = AdaSubject,
        AccountToken = "acct-0f3c9e",
        Items = [new LineItem { ProductId = "premium", PlanId = "yearly" }],
        SubscriptionStatus = SubscriptionStatus.Active,
        ExpiresAt = Now.AddDays(10),
        ObservedAt = Now,
        UpdatedAt = Now,
    };

    /// <summary>The in-memory store with switches: a failing store grant list, a gate on the lists, a slow add.</summary>
    private sealed class SwitchStore(InMemoryEntitlementStore inner) : IEntitlementStore
    {
        public bool FailStoreGrants { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public TaskCompletionSource? SlowAdd { get; set; }

        public volatile bool SlowAddEntered;

        public async Task<IReadOnlyList<StoreGrant>> ListStoreGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default)
        {
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return FailStoreGrants
                ? throw new InvalidOperationException("The database is down.")
                : await inner.ListStoreGrantsAsync(subject, skip, take, ct);
        }

        public async Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default)
        {
            // The row is written, then the call hangs and ignores the token (a commit that does not answer).
            await inner.AddManualGrantAsync(grant, CancellationToken.None);
            if (SlowAdd is { } slow)
            {
                SlowAddEntered = true;
                await slow.Task;
            }
        }

        public Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default) => inner.ListManualGrantsAsync(subject, skip, take, ct);

        public Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default) => inner.DeleteSubjectAsync(subject, ct);

        public Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default) => inner.FindStoreGrantAsync(store, storeKey, ct);

        public Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now, CancellationToken ct = default) => inner.ListActiveGrantsAsync(subject, now, ct);

        public Task<IReadOnlyList<StoreGrant>> ListStoreGrantsToRefreshAsync(DateTimeOffset expiresBefore, DateTimeOffset observedBefore, int limit, CancellationToken ct = default) => inner.ListStoreGrantsToRefreshAsync(expiresBefore, observedBefore, limit, ct);

        public Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey, CancellationToken ct = default) => inner.MarkSupersededAsync(store, oldStoreKey, newStoreKey, ct);

        public Task<bool> RevokeManualGrantAsync(Guid id, DateTimeOffset revokedAt, string revokedBy, string? reason, CancellationToken ct = default) => inner.RevokeManualGrantAsync(id, revokedAt, revokedBy, reason, ct);

        public Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default) => inner.UpsertStoreGrantAsync(grant, ct);
    }
}
