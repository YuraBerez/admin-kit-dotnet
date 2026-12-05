using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary><see cref="BillingService.SaveCatalogChangeAsync"/>: input, permissions, version check, audit (plan sections 6 to 9).</summary>
public sealed class CatalogSaveTests : IAsyncDisposable
{
    private static readonly CatalogChange AddExport = new(CatalogItemKind.Feature, CatalogChangeOp.Add) { Key = "export", DisplayName = " Export " };

    private readonly FakeAuthorization _access = new("billing.read", "billing.catalog");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeAuditLog _audit = new();
    private readonly ControlledCatalogStore _store = new();
    private ServiceProvider? _provider;

    [Fact]
    public async Task A_change_from_the_current_version_is_saved_and_audited_as_succeeded()
    {
        var result = await Service().SaveCatalogChangeAsync(AddExport, "v-7", "  ticket 12 ", CancellationToken.None);

        Assert.Equal(CatalogSaveStatus.Saved, result.Status);
        var saved = await _store.Inner.GetCatalogAsync();
        Assert.NotEqual("v-7", saved.Version);
        Assert.Equal("Export", saved.Features.Single(f => f.Key == "export").DisplayName);
        Assert.Equal(["billing.read", "billing.catalog"], _access.Checks);
        Assert.Equal(1, _unitOfWork.Runs);

        Assert.Equal([AdminAuditOutcome.Attempted, AdminAuditOutcome.Succeeded], _audit.Entries.Select(e => e.Outcome));
        var entry = _audit.Entries[0].Entry;
        Assert.Equal(("billing.catalog.update", "billing_catalog", (string?)null, "ticket 12"), (entry.Action, entry.TargetType, entry.TargetId, entry.Reason));
        Assert.Equal("""{"kind":"feature","op":"add","item":null}""", Json(entry.Before));
        Assert.Equal("""{"kind":"feature","op":"add","item":{"key":"export","displayName":"Export"}}""", Json(entry.After));
        Assert.Equal(Json(entry.After), Json(_audit.Entries[1].After));
        Assert.Equal("ticket 12", _audit.Entries[1].Reason);
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict_saves_nothing_and_is_audited_as_failed()
    {
        var result = await Service().SaveCatalogChangeAsync(AddExport, "v-6", null, CancellationToken.None);

        Assert.Equal(CatalogSaveStatus.Conflict, result.Status);
        Assert.Equal(0, _store.Saves);
        Assert.Equal("v-7", (await _store.Inner.GetCatalogAsync()).Version);
        Assert.Equal((AdminAuditOutcome.Failed, "conflict"), (_audit.Entries[1].Outcome, _audit.Entries[1].Reason));
        Assert.Null(_audit.Entries[0].Entry.Reason);
    }

    [Fact]
    public async Task A_parallel_save_between_the_read_and_the_save_is_a_conflict()
    {
        _store.BeforeSave = () => _store.Inner.SaveCatalogAsync(BillingTestKit.Catalog(), "v-7");

        var result = await Service().SaveCatalogChangeAsync(AddExport, "v-7", null, CancellationToken.None);

        Assert.Equal(CatalogSaveStatus.Conflict, result.Status);
        Assert.DoesNotContain((await _store.Inner.GetCatalogAsync()).Features, f => f.Key == "export");
        Assert.Equal((AdminAuditOutcome.Failed, "conflict"), (_audit.Entries[1].Outcome, _audit.Entries[1].Reason));
    }

    [Fact]
    public async Task A_remove_while_referenced_is_refused_before_the_save_and_audited_as_invalid()
    {
        var result = await Service().SaveCatalogChangeAsync(new CatalogChange(CatalogItemKind.Feature, CatalogChangeOp.Remove) { Key = "no_ads" }, "v-7", null, CancellationToken.None);

        Assert.Equal(new CatalogSaveResult(CatalogSaveStatus.InUse, "premium, basic"), result);
        Assert.Equal(0, _store.Saves);
        Assert.Equal((AdminAuditOutcome.Failed, "invalid"), (_audit.Entries[1].Outcome, _audit.Entries[1].Reason));
        Assert.Equal("""{"kind":"feature","op":"remove","item":{"key":"no_ads","displayName":"No ads"}}""", Json(_audit.Entries[0].Entry.Before));
        Assert.Equal("""{"kind":"feature","op":"remove","item":null}""", Json(_audit.Entries[0].Entry.After));
    }

    [Fact]
    public async Task A_change_of_a_missing_row_is_not_found()
    {
        var result = await Service().SaveCatalogChangeAsync(new CatalogChange(CatalogItemKind.Product, CatalogChangeOp.Change) { Store = Store.AppStore, ProductId = "gone" }, "v-7", null, CancellationToken.None);

        Assert.Equal(CatalogSaveStatus.NotFound, result.Status);
        Assert.Equal((AdminAuditOutcome.Failed, "not_found"), (_audit.Entries[1].Outcome, _audit.Entries[1].Reason));
    }

    [Fact]
    public async Task Invalid_input_throws_before_the_permission_check_and_writes_no_audit_entry()
    {
        var service = Service();

        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveCatalogChangeAsync(AddExport with { Key = "Export" }, "v-7", null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveCatalogChangeAsync(AddExport, "v-7", new string('r', 501), CancellationToken.None));

        Assert.Empty(_access.Checks);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Without_billing_catalog_the_store_is_not_called_and_nothing_is_audited()
    {
        _access.Granted.Remove("billing.catalog");

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => Service().SaveCatalogChangeAsync(AddExport, "v-7", null, CancellationToken.None));

        Assert.Equal("billing.catalog", ex.Permission);
        Assert.Equal(0, _store.Reads);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Without_billing_read_the_write_is_denied()
    {
        _access.Granted.Remove("billing.read");

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => Service().SaveCatalogChangeAsync(AddExport, "v-7", null, CancellationToken.None));

        Assert.Equal("billing.read", ex.Permission);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Without_a_catalog_store_the_save_is_refused()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(catalogStore: false).SaveCatalogChangeAsync(AddExport, "v-7", null, CancellationToken.None));

        Assert.Empty(_access.Checks);
    }

    [Fact]
    public async Task A_save_that_does_not_answer_in_the_timeout_fails_as_a_timeout_and_is_audited_with_the_cancel()
    {
        var never = new TaskCompletionSource<bool>();
        _store.Save = ct =>
        {
            ct.Register(() => never.TrySetCanceled(ct));
            return never.Task;
        };
        var call = Service(TimeSpan.FromSeconds(5)).SaveCatalogChangeAsync(AddExport, "v-7", null, CancellationToken.None);

        _time.Advance(TimeSpan.FromSeconds(5));

        var ex = await Assert.ThrowsAsync<BillingException>(() => call);
        Assert.True(ex.TimedOut);
        Assert.Equal("catalog.save", ex.Operation);
        Assert.Equal(2, _audit.Entries.Count);
        Assert.Equal((AdminAuditOutcome.Failed, "TaskCanceledException"), (_audit.Entries[1].Outcome, _audit.Entries[1].Reason));
    }

    [Fact]
    public async Task The_timeout_does_not_cover_the_audit_write_before_the_save()
    {
        // The attempted entry takes longer than the timeout; the timeout starts only with the store call.
        _audit.BeforeOperation = () => _time.Advance(TimeSpan.FromSeconds(10));

        var result = await Service(TimeSpan.FromSeconds(5)).SaveCatalogChangeAsync(AddExport, "v-7", null, CancellationToken.None);

        Assert.Equal(CatalogSaveStatus.Saved, result.Status);
        Assert.Equal([AdminAuditOutcome.Attempted, AdminAuditOutcome.Succeeded], _audit.Entries.Select(e => e.Outcome));
    }

    [Fact]
    public async Task A_failing_save_is_audited_as_failed_and_thrown_as_an_error()
    {
        _store.Save = _ => Task.FromException<bool>(new InvalidOperationException("The database is down."));

        var ex = await Assert.ThrowsAsync<BillingException>(() => Service().SaveCatalogChangeAsync(AddExport, "v-7", null, CancellationToken.None));

        Assert.False(ex.TimedOut);
        Assert.Equal((AdminAuditOutcome.Failed, "InvalidOperationException"), (_audit.Entries[1].Outcome, _audit.Entries[1].Reason));
    }

    [Fact]
    public async Task The_read_and_the_save_run_in_two_child_scopes()
    {
        await Service().SaveCatalogChangeAsync(AddExport, "v-7", null, CancellationToken.None);

        Assert.Equal(2, _store.Scopes.Count);
        Assert.Equal(2, _store.Scopes.Distinct().Count());
    }

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    private static string Json(object? value) => System.Text.Json.JsonSerializer.Serialize(value);

    private BillingService Service(TimeSpan? timeout = null, bool catalogStore = true)
    {
        var services = new ServiceCollection();
        services.AddScoped<ScopeMarker>();
        if (catalogStore)
        {
            services.AddScoped<IEntitlementCatalogStore>(sp =>
            {
                _store.Scopes.Add(sp.GetRequiredService<ScopeMarker>());
                return _store;
            });
        }

        _provider = services.BuildServiceProvider();
        return new BillingService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _access,
            BillingTestKit.Settings(timeout),
            _provider.GetRequiredService<IServiceProviderIsService>(),
            _unitOfWork,
            _audit,
            new FakeAdminContext(),
            _time,
            new ListLogger<BillingService>());
    }

    private sealed class ScopeMarker;

    /// <summary>An in-memory catalog store (version <c>v-7</c>) whose save the test can replace.</summary>
    private sealed class ControlledCatalogStore : IEntitlementCatalogStore
    {
        public InMemoryEntitlementCatalogStore Inner { get; } = new(BillingTestKit.Catalog());

        public List<object> Scopes { get; } = [];

        public int Reads { get; private set; }

        public int Saves { get; private set; }

        public Func<Task>? BeforeSave { get; set; }

        public Func<CancellationToken, Task<bool>>? Save { get; set; }

        public ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default)
        {
            Reads++;
            return Inner.GetCatalogAsync(ct);
        }

        public async Task<bool> SaveCatalogAsync(EntitlementCatalog catalog, string expectedVersion, CancellationToken ct = default)
        {
            Saves++;
            if (BeforeSave is not null)
            {
                await BeforeSave();
            }

            return Save is null ? await Inner.SaveCatalogAsync(catalog, expectedVersion, ct) : await Save(ct);
        }
    }
}
