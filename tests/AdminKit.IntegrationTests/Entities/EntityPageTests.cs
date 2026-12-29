using System.Net;
using AdminKit.Entities;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Security;
using AdminKit.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.IntegrationTests.Entities;

/// <summary>
/// The entity pages and the query pipeline over the test host contexts in the schema <c>app</c>:
/// a pooled context (<c>product</c>: Guid key, enum as text, jsonb, owned address, child
/// collection, base scope) and a context factory (<c>ledger_entry</c>: int key, no count,
/// <c>timestamp without time zone</c>). Spikes S1 (projection, ILIKE escape, owned sort) and S2
/// (child scope per call, timeout).
/// </summary>
public sealed class EntityPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    internal static readonly IReadOnlyDictionary<string, string?> Entities = new Dictionary<string, string?> { ["AdminKit:Entities"] = "true" };

    [Fact]
    public async Task The_list_shows_the_rows_of_the_base_scope_with_the_default_sort_and_masks_the_sensitive_member()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, "entities.product.read");

        var html = await GetAsync(client, "/admin/entities/product", host.AdminCookie(admin, mfa: true));

        // UpdatedAt descending: the shirt (Dec 2), the lamp (Dec 1), the chair (Nov 30).
        var shirt = html.IndexOf("100% cotton_shirt", StringComparison.Ordinal);
        var lamp = html.IndexOf("Desk lamp", StringComparison.Ordinal);
        var chair = html.IndexOf("Chair", StringComparison.Ordinal);
        Assert.True(shirt > 0 && shirt < lamp && lamp < chair, "default sort");
        Assert.DoesNotContain("Hidden prototype", html, StringComparison.Ordinal);
        Assert.DoesNotContain("supplier-secret", html, StringComparison.Ordinal);
        Assert.Contains("***", html, StringComparison.Ordinal);
        Assert.Contains("href=\"entities/product/details?id=00000000-0000-0000-0000-000000000001\"", html, StringComparison.Ordinal);
        Assert.Contains("Page 1 of 1 (3 rows)", html, StringComparison.Ordinal);
        Assert.Contains("2026-12-01 09:00", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_row_link_shows_on_the_list_and_the_detail_page_only_with_its_permission()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var reader = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read"), mfa: true);
        var editor = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.update"), mfa: true);
        var link = $"href=\"/admin/products/media?id={TestShop.Lamp}\"";
        var detail = "/admin/entities/product/details?id=" + TestShop.Lamp;

        Assert.Contains(link, await GetAsync(client, "/admin/entities/product", editor), StringComparison.Ordinal);
        Assert.Contains(link, await GetAsync(client, detail, editor), StringComparison.Ordinal);
        Assert.DoesNotContain("/admin/products/media", await GetAsync(client, "/admin/entities/product", reader), StringComparison.Ordinal);
        Assert.DoesNotContain("/admin/products/media", await GetAsync(client, detail, reader), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_query_string_filters_and_sorts_the_list_and_bad_values_are_ignored()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var cookie = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read"), mfa: true);

        var active = await GetAsync(client, "/admin/entities/product?f.status=Active", cookie);
        var range = await GetAsync(client, "/admin/entities/product?f.price.min=20&f.price.max=30", cookie);
        var city = await GetAsync(client, "/admin/entities/product?sort=warehouse_city", cookie);
        var bad = await GetAsync(client, "/admin/entities/product?f.status=Gone&f.price.min=x&sort=internal_note&page=-1", cookie);

        Assert.Contains("Desk lamp", active, StringComparison.Ordinal);
        Assert.DoesNotContain("Chair", active, StringComparison.Ordinal);
        Assert.Contains("Desk lamp", range, StringComparison.Ordinal);
        Assert.DoesNotContain("Chair", range, StringComparison.Ordinal);
        Assert.DoesNotContain("cotton", range, StringComparison.Ordinal);
        Assert.True(city.IndexOf("Chair", StringComparison.Ordinal) < city.IndexOf("Desk lamp", StringComparison.Ordinal), "Amsterdam before Berlin");
        Assert.True(city.IndexOf("Desk lamp", StringComparison.Ordinal) < city.IndexOf("cotton", StringComparison.Ordinal), "Berlin before Paris");
        Assert.Contains("Page 1 of 1 (3 rows)", bad, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_detail_page_shows_the_fields_the_pair_the_json_and_the_children_and_masks_the_note_without_update()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var url = "/admin/entities/product/details?id=" + TestShop.Lamp;

        var reader = await GetAsync(client, url, host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read"), mfa: true));
        var editor = await GetAsync(client, url, host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.update"), mfa: true));

        Assert.Contains("<h1", reader, StringComparison.Ordinal);
        Assert.Contains("Desk lamp", reader, StringComparison.Ordinal);
        Assert.Contains("48.137154, 11.576124", reader, StringComparison.Ordinal);
        Assert.Contains("adminkit-entity-json", reader, StringComparison.Ordinal);
        Assert.Contains("color", reader, StringComparison.Ordinal);
        Assert.Contains("LAMP-S", reader, StringComparison.Ordinal);
        Assert.Contains("LAMP-L", reader, StringComparison.Ordinal);
        Assert.DoesNotContain("supplier-secret", reader, StringComparison.Ordinal);
        Assert.Contains("***", reader, StringComparison.Ordinal);
        Assert.Contains("supplier-secret", editor, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_owned_collection_is_read_in_the_order_of_its_key_owner_and_ordinal()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var product = host.Services.GetRequiredService<AdminEntityCatalog>().Find("product")!;
        var labels = product.Children.Single(c => c.Key == "labels");
        await using var scope = host.Services.CreateAsyncScope();
        var model = scope.ServiceProvider.GetRequiredService<TestShopDbContext>().Model;

        var order = ((AdminEntityChildSet<Product, Label>)labels).KeyOf(model).Select(p => p.Name).ToList();
        var record = await product.FindAsync(scope.ServiceProvider, TestShop.Lamp.ToString(), sensitive: false, default);

        Assert.Equal(["ProductId", "Id"], order);
        var rows = record!.Children.Single(c => c.Set == labels).Rows;
        Assert.Equal(["label-zeta", "label-alpha", "label-mid"], rows.Select(r => (string)r[0]!));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-0000000000ff")]
    [InlineData("00000000-0000-0000-0000-00000000abcd")]
    [InlineData("not-a-guid")]
    public async Task A_row_outside_the_scope_or_unknown_is_not_found(string id)
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();

        var html = await GetAsync(client, "/admin/entities/product/details?id=" + id, host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.update"), mfa: true));

        Assert.Contains("The row was not found.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden prototype", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/admin/entities/unknown")]
    [InlineData("/admin/entities/Product")]
    [InlineData("/admin/entities/unknown/details?id=1")]
    public async Task An_unknown_entity_gives_the_not_found_content(string url)
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();

        var html = await GetAsync(client, url, host.AdminCookie(await RoleRows.SuperAdminAsync(db), mfa: true));

        Assert.Contains("adminkit-route-not-found", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_permission_of_the_entity_the_page_is_denied_and_no_row_renders()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var cookie = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.ledger_entry.read"), mfa: true);

        var html = await GetAsync(client, "/admin/entities/product", cookie);

        Assert.Contains("adminkit-route-denied", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Desk lamp", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_search_escapes_like_wildcards_and_searches_the_owned_member()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var product = host.Services.GetRequiredService<AdminEntityCatalog>().Find("product")!;

        Assert.Equal(["100% cotton_shirt"], await NamesAsync(host, product, new AdminEntityQuery { Search = "0% cotton_" }));
        Assert.Empty(await NamesAsync(host, product, new AdminEntityQuery { Search = "%" + "_" }));
        Assert.Equal(["Desk lamp"], await NamesAsync(host, product, new AdminEntityQuery { Search = "berl" }));
        Assert.Equal(["Desk lamp"], await NamesAsync(host, product, new AdminEntityQuery { Search = "LAMP" }));
    }

    [Fact]
    public async Task A_factory_context_reads_without_a_count_and_filters_a_local_timestamp()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var ledger = host.Services.GetRequiredService<AdminEntityCatalog>().Find("ledger_entry")!;
        var booked = ledger.Column("booked_on")!;
        Assert.True(booked.LocalTimestamp);

        await using var scope = host.Services.CreateAsyncScope();
        var first = await ledger.QueryAsync(scope.ServiceProvider, new AdminEntityQuery { PageSize = 25 }, default);
        var last = await ledger.QueryAsync(scope.ServiceProvider, new AdminEntityQuery { PageSize = 25, PageIndex = 1 }, default);
        var days = await ledger.QueryAsync(
            scope.ServiceProvider,
            new AdminEntityQuery { Filters = new Dictionary<string, AdminEntityFilterValue> { ["booked_on"] = new(null, AdminEntityValues.Parse(booked, "2026-11-10"), AdminEntityValues.Parse(booked, "2026-11-12", upper: true)) } },
            default);

        Assert.Null(first.TotalCount);
        Assert.True(first.HasMore);
        Assert.Equal(25, first.Rows.Count);
        Assert.Equal("1", first.Rows[0].Id);
        Assert.False(last.HasMore);
        Assert.Equal(5, last.Rows.Count);
        Assert.Equal(["10", "11", "12"], days.Rows.Select(r => r.Id));
    }

    [Fact]
    public async Task A_slow_query_stops_at_the_timeout_and_the_list_shows_the_timeout_error()
    {
        var db = await MigratedDatabaseAsync();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        await using var host = PipelineHost.Create("plain", connectionString: db, extra: new Dictionary<string, string?>
        {
            ["AdminKit:Entities"] = "true",
            ["AdminKit:EntityDelaySeconds"] = "600",
            ["AdminKit:EntityTimeoutSeconds"] = "1",
        }, services: s => s.AddSingleton<TimeProvider>(time));
        using var client = host.Client();
        var cookie = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.ledger_entry.read"), mfa: true);

        // The query waits for its token. The timeout runs on the fake clock, so no real time decides the result:
        // move the clock past the timeout until the answer arrives (a jump before the timer starts is harmless).
        var request = GetAsync(client, "/admin/entities/ledger_entry", cookie);
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (!request.IsCompleted)
        {
            time.Advance(TimeSpan.FromSeconds(2));
            await Task.WhenAny(request, Task.Delay(20, guard.Token));
        }

        Assert.Contains("The database did not answer in time.", await request, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_start_checks_the_registrations_against_the_ef_model()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);

        var catalog = host.Services.GetRequiredService<AdminEntityCatalog>();

        Assert.Empty(catalog.Errors);
        Assert.Empty(catalog.CheckModel(host.Services));
        Assert.Equal(AdminEntityKind.Json, catalog.Find("product")!.Fields.Single(f => f.Key == "attributes").Kind);
    }

    private static async Task<List<string>> NamesAsync(TestHostFactory host, AdminEntity product, AdminEntityQuery query)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AdminContext>();
        var page = await product.QueryAsync(scope.ServiceProvider, query, default);
        return page.Rows.Select(r => (string)r.Values[0]!).ToList();
    }

    private static TestHostFactory Host(string db) => PipelineHost.Create("plain", connectionString: db, extra: Entities);

    private static async Task<string> GetAsync(HttpClient client, string url, string cookie)
    {
        using var response = await client.GetAsync(url, cookie);
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"{url}: {(int)response.StatusCode} {response.Headers.Location}");
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
