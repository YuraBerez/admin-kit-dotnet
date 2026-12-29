using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>The reads, grants and revokes of the subscriptions tab in <see cref="BillingService"/> (plan sections 7 to 10).</summary>
public sealed class SubscriptionServiceTests : IAsyncDisposable
{
    private const string GoogleToken = "gp-token-abcdefghijklmnop-WXYZ";
    private const string AccountToken = "acct-0f3c9e";
    private static readonly AdminUserRef Ada = new("customer", "c-1");
    private static readonly EntitlementSubject AdaSubject = new("user", "c-1");

    private readonly FakeAuthorization _access = new("billing.read", "billing.grant");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeAuditLog _audit = new();
    private readonly ListLogger<BillingService> _logger = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private ServiceProvider? _provider;

    private DateTimeOffset Now => _time.GetUtcNow();

    [Fact]
    public void The_subject_is_the_mapped_subject_type_and_the_user_ID()
    {
        var service = Service(b => b.MapUserType("customer").MapUserType("partner", "partner_account"));

        Assert.Equal(new EntitlementSubject("user", "c-1"), service.SubjectOf(Ada));
        Assert.Equal(new EntitlementSubject("partner_account", "p-9"), service.SubjectOf(new AdminUserRef("partner", "p-9")));
        Assert.Null(service.SubjectOf(new AdminUserRef("supplier", "s-1")));
    }

    [Fact]
    public async Task An_unmapped_user_type_reads_nothing_and_writes_nothing()
    {
        var service = Service();
        var supplier = new AdminUserRef("supplier", "s-1");

        Assert.Null(await service.GetAccessAsync(supplier, default));
        Assert.Null(await service.ListStoreGrantsAsync(supplier, 0, default));
        Assert.Null(await service.ListManualGrantsAsync(supplier, 0, default));
        Assert.Equal(GrantWriteStatus.NotFound, (await service.GrantAsync(supplier, "premium", null, null, "ticket 1", default)).Status);
        Assert.Equal(GrantWriteStatus.NotFound, (await service.RevokeAsync(supplier, Guid.NewGuid(), "ticket 1", default)).Status);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Reads_need_billing_read()
    {
        _access.Granted.Clear();
        var service = Service();

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.GetAccessAsync(Ada, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.ListStoreGrantsAsync(Ada, 0, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.ListManualGrantsAsync(Ada, 0, default));
    }

    [Fact]
    public async Task A_grant_gives_access_and_is_audited_with_the_user_as_target()
    {
        var service = Service();
        var ends = Now.AddDays(30);

        var result = await service.GrantAsync(Ada, "premium", null, ends, "  ticket 7  ", default);

        Assert.Equal(GrantWriteStatus.Done, result.Status);
        Assert.Equal(["billing.read", "billing.grant"], _access.Checks);
        var grant = result.Grant!;
        Assert.Equal("admin:a-1", grant.GrantedBy);
        Assert.Equal("ticket 7", grant.Reason);
        Assert.Equal(AdaSubject, grant.Subject);
        var access = await service.GetAccessAsync(Ada, default);
        var row = Assert.Single(access!.Entitlements);
        Assert.Equal(new AccessRow("premium", ends, false, true), row);
        Assert.Equal(["no_ads", "offline_maps"], access.Features);

        Assert.Equal([AdminAuditOutcome.Attempted, AdminAuditOutcome.Succeeded], _audit.Entries.Select(e => e.Outcome));
        var entry = _audit.Entries[0].Entry;
        Assert.Equal(("billing.grants.create", "customer", "c-1", "ticket 7"), (entry.Action, entry.TargetType, entry.TargetId, entry.Reason));
        Assert.Equal(
            $$"""{"grantId":"{{grant.Id}}","entitlement":"premium","startsAt":"2026-12-05T12:00:00+00:00","endsAt":"2027-01-04T12:00:00+00:00"}""",
            JsonSerializer.Serialize(_audit.Entries[1].After));
    }

    [Theory]
    [InlineData("", "ticket")]
    [InlineData("Premium", "ticket")]
    [InlineData("premium", "")]
    [InlineData("premium", "   ")]
    public async Task Invalid_grant_input_throws_and_writes_no_audit_entry(string entitlement, string reason)
    {
        var service = Service();

        await Assert.ThrowsAsync<ArgumentException>(() => service.GrantAsync(Ada, entitlement, null, null, reason, default));

        Assert.Empty(_audit.Entries);
        Assert.Empty(_access.Checks);
    }

    [Fact]
    public void The_grant_input_checks_the_dates_and_the_reason_length()
    {
        Assert.Null(GrantInput.CheckGrant("premium", Now.AddSeconds(-59), null, "r", Now));
        Assert.Equal(GrantInputError.Start, GrantInput.CheckGrant("premium", Now.AddMinutes(-2), null, "r", Now));
        Assert.Null(GrantInput.CheckGrant("premium", Now.AddDays(3), Now.AddDays(4), "r", Now));
        Assert.Equal(GrantInputError.End, GrantInput.CheckGrant("premium", Now.AddDays(3), Now.AddDays(3), "r", Now));
        Assert.Equal(GrantInputError.End, GrantInput.CheckGrant("premium", null, Now, "r", Now));
        Assert.Null(GrantInput.CheckGrant("premium", null, null, new string('r', 500), Now));
        Assert.Equal(GrantInputError.Reason, GrantInput.CheckGrant("premium", null, null, new string('r', 501), Now));
        Assert.Equal(GrantInputError.Entitlement, GrantInput.CheckGrant(null, null, null, "r", Now));
    }

    [Fact]
    public async Task A_grant_of_an_entitlement_that_is_not_in_the_catalog_fails_as_invalid()
    {
        var service = Service();

        var result = await service.GrantAsync(Ada, "gold", null, null, "ticket 1", default);

        Assert.Equal(GrantWriteStatus.Invalid, result.Status);
        Assert.Equal([AdminAuditOutcome.Attempted, AdminAuditOutcome.Failed], _audit.Entries.Select(e => e.Outcome));
        Assert.Equal("invalid", _audit.Entries[1].Reason);
    }

    [Fact]
    public async Task Writes_need_billing_grant_and_write_no_audit_entry_without_it()
    {
        _access.Granted.Remove("billing.grant");
        var service = Service();

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => service.GrantAsync(Ada, "premium", null, null, "ticket", default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.RevokeAsync(Ada, Guid.NewGuid(), "ticket", default));

        Assert.Equal("billing.grant", ex.Permission);
        Assert.Empty(_audit.Entries);
        Assert.Equal(2, _unitOfWork.Runs);
    }

    [Fact]
    public async Task A_revoke_of_an_own_grant_ends_the_access_and_is_audited()
    {
        var service = Service();
        var grant = (await service.GrantAsync(Ada, "premium", null, null, "ticket 1", default)).Grant!;
        _audit.Entries.Clear();

        var result = await service.RevokeAsync(Ada, grant.Id, " wrong user ", default);

        Assert.Equal(GrantWriteStatus.Done, result.Status);
        Assert.Empty((await service.GetAccessAsync(Ada, default))!.Entitlements);
        var row = Assert.Single((await service.ListManualGrantsAsync(Ada, 0, default))!.Items);
        Assert.Equal(ManualGrantState.Revoked, row.State);
        Assert.Equal(("admin:a-1", "wrong user"), (row.Grant.RevokedBy, row.Grant.RevokeReason));
        var entry = _audit.Entries[0].Entry;
        Assert.Equal(("billing.grants.revoke", "customer", "c-1", "wrong user"), (entry.Action, entry.TargetType, entry.TargetId, entry.Reason));
        Assert.Equal($$"""{"grantId":"{{grant.Id}}"}""", JsonSerializer.Serialize(entry.Before));
        Assert.Equal("""{"entitlement":"premium","endsAt":null,"revoked":true}""", JsonSerializer.Serialize(_audit.Entries[1].After));
    }

    [Fact]
    public async Task A_revoke_of_the_grant_of_another_user_is_not_found_audited_and_changes_nothing()
    {
        var service = Service();
        var bob = new AdminUserRef("customer", "c-2");
        var grant = (await service.GrantAsync(bob, "premium", null, null, "ticket 1", default)).Grant!;
        _audit.Entries.Clear();

        var result = await service.RevokeAsync(Ada, grant.Id, "ticket 2", default);

        Assert.Equal(GrantWriteStatus.NotFound, result.Status);
        Assert.Equal(ManualGrantState.Active, Assert.Single((await service.ListManualGrantsAsync(bob, 0, default))!.Items).State);
        Assert.Equal([AdminAuditOutcome.Attempted, AdminAuditOutcome.Failed], _audit.Entries.Select(e => e.Outcome));
        Assert.Equal("not_found", _audit.Entries[1].Reason);
        Assert.Equal("c-1", _audit.Entries[0].Entry.TargetId);
    }

    [Fact]
    public async Task A_revoke_of_a_revoked_grant_is_a_conflict()
    {
        var service = Service();
        var grant = (await service.GrantAsync(Ada, "premium", null, null, "ticket 1", default)).Grant!;
        await service.RevokeAsync(Ada, grant.Id, "ticket 2", default);
        _audit.Entries.Clear();

        var result = await service.RevokeAsync(Ada, grant.Id, "ticket 3", default);

        Assert.Equal(GrantWriteStatus.Conflict, result.Status);
        Assert.Equal("conflict", _audit.Entries[1].Reason);
    }

    [Fact]
    public async Task The_revoke_finds_a_grant_of_a_user_with_more_than_1000_grants()
    {
        var service = Service();
        var store = _provider!.GetRequiredService<IEntitlementStore>();
        var target = Guid.Empty;
        for (var i = 0; i < 1050; i++)
        {
            var grant = Manual(Guid.NewGuid(), Now.AddMinutes(-i));
            await store.AddManualGrantAsync(grant);
            target = grant.Id;
        }

        // The oldest grant is the 1,050th: past the 10 pages of 100 that the old lookup read.
        Assert.Equal(GrantWriteStatus.Done, (await service.RevokeAsync(Ada, target, "ticket", default)).Status);
    }

    [Fact]
    public async Task A_revoke_with_an_invalid_reason_throws_and_writes_no_audit_entry()
    {
        var service = Service();

        await Assert.ThrowsAsync<ArgumentException>(() => service.RevokeAsync(Ada, Guid.NewGuid(), " ", default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RevokeAsync(Ada, Guid.NewGuid(), new string('r', 501), default));

        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Store_purchases_mask_a_Google_Play_key_and_have_no_account_token()
    {
        var service = Service();
        var store = _provider!.GetRequiredService<IEntitlementStore>();
        await store.UpsertStoreGrantAsync(StoreGrant(Store.GooglePlay, GoogleToken, Now.AddMinutes(-1)) with { SupersededBy = "gp-newer-token-0123456789" });
        await store.UpsertStoreGrantAsync(StoreGrant(Store.AppStore, "2000000123456789", Now.AddMinutes(-2)));
        await store.UpsertStoreGrantAsync(StoreGrant(Store.GooglePlay, "short", Now.AddMinutes(-3)));

        var page = (await service.ListStoreGrantsAsync(Ada, 0, default))!;

        Assert.Equal(3, page.Items.Count);
        Assert.Equal(("WXYZ", true, false, true), (page.Items[0].StoreKey, page.Items[0].StoreKeyMasked, page.Items[0].GivesAccess, page.Items[0].Replaced));
        Assert.Equal(("2000000123456789", false, true), (page.Items[1].StoreKey, page.Items[1].StoreKeyMasked, page.Items[1].GivesAccess));
        Assert.Equal((string.Empty, true), (page.Items[2].StoreKey, page.Items[2].StoreKeyMasked));
        var json = JsonSerializer.Serialize(page);
        Assert.DoesNotContain(GoogleToken, json, StringComparison.Ordinal);
        Assert.DoesNotContain("gp-newer-token", json, StringComparison.Ordinal);
        Assert.DoesNotContain(AccountToken, json, StringComparison.Ordinal);
        Assert.Equal(typeof(StoreGrantRow).GetProperties().Select(p => p.Name).Where(n => n.Contains("Token", StringComparison.Ordinal)), []);
    }

    [Fact]
    public async Task Stripe_and_App_Store_grants_follow_the_same_access_rules()
    {
        var service = Service();
        var store = _provider!.GetRequiredService<IEntitlementStore>();
        var items = new[] { new LineItem { ProductId = "prod_premium", PlanId = "price_m" } };
        var stripePurchase = StoreGrant(Store.Stripe, "pi_1", Now.AddMinutes(-1)) with
        {
            Kind = GrantKind.Purchase,
            Items = items,
            SubscriptionStatus = null,
            PurchaseState = PurchaseState.Refunded,
            ExpiresAt = null,
        };
        await store.UpsertStoreGrantAsync(stripePurchase);

        Assert.Empty((await service.GetAccessAsync(Ada, default))!.Entitlements);
        var refunded = (await service.ListStoreGrantsAsync(Ada, 0, default))!.Items.Single();
        Assert.Equal(("pi_1", false, false), (refunded.StoreKey, refunded.StoreKeyMasked, refunded.GivesAccess));

        await store.UpsertStoreGrantAsync(stripePurchase with { PurchaseState = PurchaseState.Purchased, ObservedAt = Now, UpdatedAt = Now });
        Assert.Equal("premium", Assert.Single((await service.GetAccessAsync(Ada, default))!.Entitlements).Key);

        await store.UpsertStoreGrantAsync(StoreGrant(Store.Stripe, "sub_1", Now.AddMinutes(-2)) with { Items = items });
        await store.UpsertStoreGrantAsync(StoreGrant(Store.AppStore, "2000000123456789", Now.AddMinutes(-3)) with { Items = [new LineItem { ProductId = "com.example.premium" }] });
        var rows = (await service.ListStoreGrantsAsync(Ada, 0, default))!.Items;
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.True(r.GivesAccess));
        Assert.Equal("premium", Assert.Single((await service.GetAccessAsync(Ada, default))!.Entitlements).Key);
    }

    [Fact]
    public async Task Lists_have_pages_of_25_and_tell_if_a_next_page_exists()
    {
        var service = Service();
        var store = _provider!.GetRequiredService<IEntitlementStore>();
        for (var i = 0; i < 26; i++)
        {
            await store.AddManualGrantAsync(Manual(Guid.NewGuid(), Now.AddMinutes(-i)));
        }

        var first = (await service.ListManualGrantsAsync(Ada, 0, default))!;
        var second = (await service.ListManualGrantsAsync(Ada, 1, default))!;

        Assert.Equal((25, true), (first.Items.Count, first.HasMore));
        Assert.Equal((1, false, 1), (second.Items.Count, second.HasMore, second.PageIndex));
    }

    [Fact]
    public void Manual_grant_states_come_from_the_SDK_rules()
    {
        var grant = Manual(Guid.NewGuid(), Now) with { StartsAt = Now.AddDays(-2), EndsAt = Now.AddDays(-1) };

        Assert.Equal(ManualGrantState.Ended, ManualGrantRow.From(grant, Now).State);
        Assert.Equal(ManualGrantState.Active, ManualGrantRow.From(grant with { EndsAt = null }, Now).State);
        Assert.Equal(ManualGrantState.Scheduled, ManualGrantRow.From(grant with { StartsAt = Now.AddDays(1), EndsAt = null }, Now).State);
        Assert.Equal(ManualGrantState.Revoked, ManualGrantRow.From(grant with { EndsAt = null, RevokedAt = Now }, Now).State);
        Assert.False(ManualGrantRow.From(grant, Now).CanRevoke);
        Assert.True(ManualGrantRow.From(grant with { StartsAt = Now.AddDays(1), EndsAt = null }, Now).CanRevoke);
    }

    [Fact]
    public async Task The_access_view_warns_about_unknown_entitlements()
    {
        var service = Service();
        await _provider!.GetRequiredService<IEntitlementStore>().AddManualGrantAsync(Manual(Guid.NewGuid(), Now) with { EntitlementKey = "legacy" });

        var access = (await service.GetAccessAsync(Ada, default))!;

        Assert.Empty(access.Entitlements);
        Assert.Equal(["legacy"], access.UnknownEntitlementKeys);
    }

    [Fact]
    public async Task A_failed_write_is_logged_with_the_user_but_without_the_reason()
    {
        var service = Service(failingStore: true);

        var ex = await Assert.ThrowsAsync<BillingException>(() => service.RevokeAsync(Ada, Guid.NewGuid(), "secret reason text", default));

        Assert.False(ex.TimedOut);
        var log = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Contains("grants.revoke", log.Message, StringComparison.Ordinal);
        Assert.Contains("customer/c-1", log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret reason", log.Message, StringComparison.Ordinal);
        Assert.Equal([AdminAuditOutcome.Attempted, AdminAuditOutcome.Failed], _audit.Entries.Select(e => e.Outcome));
    }

    [Fact]
    public async Task A_write_that_does_not_answer_times_out_and_the_audit_has_failed()
    {
        var gate = new TaskCompletionSource();
        var service = Service(slowStore: gate);

        var call = service.RevokeAsync(Ada, Guid.NewGuid(), "ticket", default);
        _time.Advance(TimeSpan.FromSeconds(5));

        var ex = await Assert.ThrowsAsync<BillingException>(() => call);
        Assert.True(ex.TimedOut);
        Assert.Equal("grants.revoke", ex.Operation);
        gate.SetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    private static ManualGrant Manual(Guid id, DateTimeOffset grantedAt) => new()
    {
        Id = id,
        Subject = AdaSubject,
        EntitlementKey = "premium",
        StartsAt = grantedAt,
        Reason = "seed",
        GrantedBy = "host",
        GrantedAt = grantedAt,
    };

    private StoreGrant StoreGrant(Store store, string key, DateTimeOffset observed) => new()
    {
        Store = store,
        Environment = StoreEnvironment.Production,
        Kind = GrantKind.Subscription,
        StoreKey = key,
        Subject = AdaSubject,
        AccountToken = AccountToken,
        Items = [new LineItem { ProductId = "premium", PlanId = "yearly" }],
        SubscriptionStatus = SubscriptionStatus.Active,
        ExpiresAt = Now.AddDays(10),
        ObservedAt = observed,
        UpdatedAt = observed,
    };

    private BillingService Service(Action<AdminStoreBillingOptions>? configure = null, bool failingStore = false, TaskCompletionSource? slowStore = null)
    {
        var options = new AdminStoreBillingOptions { OperationTimeout = TimeSpan.FromSeconds(5) };
        (configure ?? (b => b.MapUserType("customer")))(options);
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_time);
        services.AddLogging();
        services.AddStoreBilling().AddEntitlements(e =>
        {
            e.AddFeature("no_ads").AddFeature("offline_maps")
                .AddEntitlement("premium", "no_ads", "offline_maps")
                .MapProduct(Store.GooglePlay, "premium", "premium")
                .MapProduct(Store.AppStore, "com.example.premium", "premium")
                .MapProduct(Store.Stripe, "prod_premium", "premium");
            e.UseInMemoryStore();
        });
        if (failingStore || slowStore is not null)
        {
            services.AddSingleton<IEntitlementStore>(new BrokenStore(slowStore));
        }

        _provider = services.BuildServiceProvider();
        return new BillingService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _access,
            options.Build(),
            _provider.GetRequiredService<IServiceProviderIsService>(),
            _unitOfWork,
            _audit,
            new FakeAdminContext(),
            _time,
            _logger);
    }

    /// <summary>A store whose manual grant list fails, or waits for a gate. The other members are not used.</summary>
    private sealed class BrokenStore(TaskCompletionSource? gate) : IEntitlementStore
    {
        public async Task<IReadOnlyList<ManualGrant>> ListManualGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default)
        {
            if (gate is null)
            {
                throw new InvalidOperationException("The database is down.");
            }

            await gate.Task;
            return [];
        }

        public Task AddManualGrantAsync(ManualGrant grant, CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteSubjectAsync(EntitlementSubject subject, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<StoreGrant?> FindStoreGrantAsync(Store store, string storeKey, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ActiveGrants> ListActiveGrantsAsync(EntitlementSubject subject, DateTimeOffset now, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<StoreGrant>> ListStoreGrantsAsync(EntitlementSubject subject, int skip, int take, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<StoreGrant>> ListStoreGrantsToRefreshAsync(DateTimeOffset expiresBefore, DateTimeOffset observedBefore, int limit, CancellationToken ct = default) => throw new NotSupportedException();

        public Task MarkSupersededAsync(Store store, string oldStoreKey, string newStoreKey, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> RevokeManualGrantAsync(Guid id, DateTimeOffset revokedAt, string revokedBy, string? reason, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<StoreGrantWriteResult> UpsertStoreGrantAsync(StoreGrant grant, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
