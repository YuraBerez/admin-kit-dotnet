using System.Net;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Security;
using AdminKit.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Entities;

/// <summary>
/// The EF write path over the test host contexts in the schema <c>app</c>
/// (docs/plans/entity-crud.md, section 6): <c>product</c> (Guid key, <c>xmin</c> token, soft delete,
/// base scope, a computed field with a setter, a row check, audit values on some fields) and
/// <c>ledger_entry</c> (int identity key, hard delete, a restricting foreign key). Every write
/// is audited with attempted and a result; the audit holds field keys, values only for
/// <c>AuditValues()</c> fields, and never a sensitive value.
/// </summary>
public sealed class EntityWriteTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws('|', a.action, a.target_type, coalesce(a.target_id, '-'), coalesce(a.reason, '-'), r.outcome, coalesce(r.target_id, '-'), r.reason), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'entities.%'
        """;

    private static readonly string[] AllProduct = ["entities.product.read", "entities.product.create", "entities.product.update", "entities.product.delete"];

    private static readonly string[] AllLedger = ["entities.ledger_entry.read", "entities.ledger_entry.create", "entities.ledger_entry.update", "entities.ledger_entry.delete"];

    private static readonly string Lamp = TestShop.Lamp.ToString();

    [Fact]
    public async Task Find_with_never_masks_every_sensitive_member_also_for_an_admin_with_update()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");

        var asUi = (await rows.FindAsync(product, Lamp, AdminSensitiveRead.AsUi))!;
        var never = (await rows.FindAsync(product, Lamp, AdminSensitiveRead.Never))!;

        Assert.DoesNotContain(asUi.Values, v => ReferenceEquals(v, AdminEntityValues.Masked));
        var masked = Enumerable.Range(0, never.Values.Count).Where(i => ReferenceEquals(never.Values[i], AdminEntityValues.Masked)).ToList();
        Assert.NotEmpty(masked);
        Assert.All(masked, i => Assert.NotNull(asUi.Values[i]));
        Assert.Equal(asUi.Values.Where((_, i) => !masked.Contains(i)), never.Values.Where((_, i) => !masked.Contains(i)));
        Assert.Equal(asUi.Version, never.Version);
    }

    [Fact]
    public async Task An_update_writes_the_changed_fields_and_audits_keys_and_only_the_opted_in_values()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");
        var loaded = (await rows.FindAsync(product, Lamp))!;

        var result = await rows.UpdateAsync(
            product,
            Lamp,
            new Dictionary<string, object?> { ["name"] = "Floor lamp", ["status"] = ProductStatus.Retired, ["internal_note"] = "new-secret-words", ["location"] = new AdminLatLng(52.5, 13.4) },
            loaded.Version,
            "catalog fix");

        Assert.True(result.Succeeded, result.Status.ToString());
        Assert.Equal("Floor lamp|Retired|new-secret-words|52.5|13.4", await Sql.ScalarAsync(db, $"SELECT concat_ws('|', \"Name\", \"Status\", \"InternalNote\", \"Lat\", \"Lng\") FROM app.products WHERE \"Id\" = '{Lamp}'"));
        Assert.Equal($"entities.product.update|entities.product|{Lamp}|catalog fix|succeeded|{Lamp}|catalog fix", await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"values": {"status": "Active"}, "changed": ["name", "status", "internal_note", "location"]}""",
            await Sql.ScalarAsync(db, "SELECT before::text FROM admin.audit_entries WHERE action = 'entities.product.update' AND outcome = 'succeeded'"));
        Assert.Equal(
            """{"values": {"status": "Retired"}, "changed": ["name", "status", "internal_note", "location"]}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'entities.product.update' AND outcome = 'succeeded'"));
        Assert.Equal(0L, await Sql.ScalarAsync(db, """
            SELECT count(*) FROM admin.audit_entries
            WHERE action LIKE 'entities.%' AND (coalesce(before::text, '') || coalesce(after::text, '')) ~ '(secret|Floor lamp|Desk lamp|52.5)'
            """));
    }

    [Fact]
    public async Task A_row_that_another_writer_changed_after_the_load_gives_a_conflict_and_is_not_overwritten()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");
        var loaded = (await rows.FindAsync(product, Lamp))!;
        Assert.NotNull(loaded.Version);

        await Sql.ExecAsync(db, $"UPDATE app.products SET \"Name\" = 'Changed elsewhere' WHERE \"Id\" = '{Lamp}'");
        var result = await rows.UpdateAsync(product, Lamp, new Dictionary<string, object?> { ["name"] = "Mine" }, loaded.Version, null);
        var reloaded = (await rows.FindAsync(product, Lamp))!;
        var retry = await rows.UpdateAsync(product, Lamp, new Dictionary<string, object?> { ["name"] = "Mine" }, reloaded.Version, null);

        Assert.Equal(AdminEntityWriteStatus.Conflict, result.Status);
        Assert.True(retry.Succeeded);
        Assert.Equal(
            $"entities.product.update|entities.product|{Lamp}|-|failed|{Lamp}|conflict,entities.product.update|entities.product|{Lamp}|-|succeeded|{Lamp}",
            await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task The_MCP_version_text_of_xmin_decodes_to_uint_and_the_preview_saves_nothing_and_writes_no_audit_entry()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");
        var loaded = (await rows.FindAsync(product, Lamp))!;
        var before = await Sql.ScalarAsync(db, $"SELECT xmin::text FROM app.products WHERE \"Id\" = '{Lamp}'");

        var decoded = AdminKit.Mcp.Tools.EntityWriteTools.Version(product.ConcurrencyTokenTypes(host.Services), AdminKit.Mcp.Tools.McpVersion.Encode(loaded.Version)!);
        var preview = await rows.PreviewUpdateAsync(product, Lamp, new Dictionary<string, object?> { ["name"] = "Preview" }, decoded, null);
        Assert.Equal(before, await Sql.ScalarAsync(db, $"SELECT xmin::text FROM app.products WHERE \"Id\" = '{Lamp}'"));
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
        var result = await rows.UpdateAsync(product, Lamp, new Dictionary<string, object?> { ["name"] = "Mine" }, decoded, null);

        Assert.IsType<uint>(Assert.Single(decoded!));
        Assert.Equal(AdminEntityWriteStatus.Succeeded, preview.Status);
        Assert.True(result.Succeeded);
        Assert.Equal("Mine", await Sql.ScalarAsync(db, $"SELECT \"Name\" FROM app.products WHERE \"Id\" = '{Lamp}'"));
    }

    [Fact]
    public async Task A_stale_version_gives_a_conflict_and_no_write()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");
        var loaded = (await rows.FindAsync(product, Lamp))!;
        var stale = new List<object?> { (uint)loaded.Version![0]! - 1 };

        var result = await rows.UpdateAsync(product, Lamp, new Dictionary<string, object?> { ["name"] = "Mine" }, stale, null);

        Assert.Equal(AdminEntityWriteStatus.Conflict, result.Status);
        Assert.Equal("Desk lamp", await Sql.ScalarAsync(db, $"SELECT \"Name\" FROM app.products WHERE \"Id\" = '{Lamp}'"));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-0000000000ff")]
    [InlineData("00000000-0000-0000-0000-0000000000de")]
    [InlineData("00000000-0000-0000-0000-00000000abcd")]
    public async Task The_scope_guard_stops_a_write_to_a_row_outside_the_scope_or_deleted_and_audits_not_found(string id)
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");
        var before = await Sql.ScalarAsync(db, "SELECT string_agg(concat_ws('|', \"Name\", \"DeletedAt\", xmin::text), ',' ORDER BY \"Id\") FROM app.products");

        var update = await rows.UpdateAsync(product, id, new Dictionary<string, object?> { ["name"] = "Taken" }, null, null);
        var delete = await rows.DeleteAsync(product, id, "cleanup");

        Assert.Equal(AdminEntityWriteStatus.NotFound, update.Status);
        Assert.Equal(AdminEntityWriteStatus.NotFound, delete.Status);
        Assert.Equal(before, await Sql.ScalarAsync(db, "SELECT string_agg(concat_ws('|', \"Name\", \"DeletedAt\", xmin::text), ',' ORDER BY \"Id\") FROM app.products"));
        Assert.Equal(
            $"entities.product.update|entities.product|{id}|-|failed|{id}|not_found,entities.product.delete|entities.product|{id}|cleanup|failed|{id}|not_found",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.audit_entries WHERE before IS NOT NULL AND action LIKE 'entities.%'"));
    }

    [Fact]
    public async Task A_soft_delete_sets_the_time_hides_the_row_and_audits_the_title_only()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");

        var result = await rows.DeleteAsync(product, Lamp, "  discontinued  ");
        var again = await rows.DeleteAsync(product, Lamp, "twice");
        var list = await rows.SearchAsync(product, new AdminEntityQuery());

        Assert.True(result.Succeeded);
        Assert.Equal(AdminEntityWriteStatus.NotFound, again.Status);
        Assert.Equal(true, await Sql.ScalarAsync(db, $"SELECT \"DeletedAt\" IS NOT NULL FROM app.products WHERE \"Id\" = '{Lamp}'"));
        Assert.Null(await rows.FindAsync(product, Lamp));
        Assert.DoesNotContain(list.Rows, r => r.Id == Lamp);
        Assert.Equal(2, list.TotalCount);
        Assert.Equal(
            $"entities.product.delete|entities.product|{Lamp}|discontinued|succeeded|{Lamp}|discontinued,entities.product.delete|entities.product|{Lamp}|twice|failed|{Lamp}|not_found",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"title": "Desk lamp"}""",
            await Sql.ScalarAsync(db, "SELECT before::text FROM admin.audit_entries WHERE action = 'entities.product.delete' AND outcome = 'succeeded'"));
        Assert.Equal(true, await Sql.ScalarAsync(db, "SELECT after IS NULL FROM admin.audit_entries WHERE action = 'entities.product.delete' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task A_hard_delete_removes_the_row_and_a_referenced_row_is_in_use()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllLedger));
        var (rows, ledger) = Service(scope, "ledger_entry");

        var removed = await rows.DeleteAsync(ledger, "2", "typo");
        var inUse = await rows.DeleteAsync(ledger, "1", "typo");

        Assert.True(removed.Succeeded);
        Assert.Equal(AdminEntityWriteStatus.InUse, inUse.Status);
        Assert.Equal("1,3", await Sql.ScalarAsync(db, "SELECT string_agg(\"Id\"::text, ',' ORDER BY \"Id\") FROM app.ledger WHERE \"Id\" <= 3"));
        Assert.Equal(
            "entities.ledger_entry.delete|entities.ledger_entry|2|typo|succeeded|2|typo,entities.ledger_entry.delete|entities.ledger_entry|1|typo|failed|1|in_use",
            await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task An_update_saves_with_a_no_tracking_host_context_and_an_as_no_tracking_scope()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, [.. AllLedger, .. AllProduct]));
        var (rows, ledger) = Service(scope, "ledger_entry");
        var product = Service(scope, "product").Entity;

        var entry = await rows.UpdateAsync(ledger, "3", new Dictionary<string, object?> { ["text"] = "Corrected" }, null, null);
        var lamp = await rows.UpdateAsync(product, Lamp, new Dictionary<string, object?> { ["name"] = "Floor lamp" }, null, null);
        var deleted = await rows.DeleteAsync(product, Lamp, "gone");

        Assert.True(entry.Succeeded && lamp.Succeeded && deleted.Succeeded);
        Assert.Equal("Corrected", await Sql.ScalarAsync(db, "SELECT \"Text\" FROM app.ledger WHERE \"Id\" = 3"));
        Assert.Equal("Floor lamp|t", await Sql.ScalarAsync(db, $"SELECT concat_ws('|', \"Name\", \"DeletedAt\" IS NOT NULL) FROM app.products WHERE \"Id\" = '{Lamp}'"));
    }

    [Fact]
    public async Task A_create_or_update_that_refers_to_a_missing_row_is_invalid_with_a_clear_message()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.ledger_line.read", "entities.ledger_line.create", "entities.ledger_line.update"));
        var (rows, lines) = Service(scope, "ledger_line");

        var create = await rows.CreateAsync(lines, new Dictionary<string, object?> { ["ledger_entry_id"] = 999 }, null);
        var update = await rows.UpdateAsync(lines, "1", new Dictionary<string, object?> { ["ledger_entry_id"] = 998 }, null, null);

        Assert.Equal(AdminEntityWriteStatus.Invalid, create.Status);
        Assert.Equal("A row that this row refers to does not exist.", create.Errors[string.Empty]);
        Assert.Equal(AdminEntityWriteStatus.Invalid, update.Status);
        Assert.Equal("1", await Sql.ScalarAsync(db, "SELECT \"LedgerEntryId\"::text FROM app.ledger_lines WHERE \"Id\" = 1"));
        Assert.Equal(
            "entities.ledger_line.create|entities.ledger_line|-|-|failed|-|invalid,entities.ledger_line.update|entities.ledger_line|1|-|failed|1|invalid",
            await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task A_create_returns_the_new_key_and_the_result_entry_has_it_as_the_target()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllLedger));
        var (rows, ledger) = Service(scope, "ledger_entry");

        var result = await rows.CreateAsync(ledger, new Dictionary<string, object?> { ["text"] = "Opening balance", ["booked_on"] = new DateTime(2026, 12, 5, 8, 30, 0, DateTimeKind.Unspecified) }, "import");

        Assert.True(result.Succeeded);
        Assert.Equal("31", result.Id);
        Assert.Equal("Opening balance|2026-12-05 08:30:00", await Sql.ScalarAsync(db, "SELECT concat_ws('|', \"Text\", \"BookedOn\") FROM app.ledger WHERE \"Id\" = 31"));
        Assert.Equal("entities.ledger_entry.create|entities.ledger_entry|-|import|succeeded|31|import", await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"changed": ["text", "booked_on"]}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'entities.ledger_entry.create' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task A_create_of_a_product_runs_the_computed_setter_and_the_row_check_gives_invalid_with_the_key_only()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");
        var values = new Dictionary<string, object?>
        {
            ["name"] = "Stool",
            ["status"] = ProductStatus.Active,
            ["price"] = 0m,
            ["warehouse_city"] = "Lyon",
            ["location"] = new AdminLatLng(45.75, 4.85),
        };

        var invalid = await rows.CreateAsync(product, values, null);
        values["price"] = 30m;
        var created = await rows.CreateAsync(product, values, null);

        Assert.Equal(AdminEntityWriteStatus.Invalid, invalid.Status);
        Assert.Equal("An active product needs a price.", invalid.Errors["price"]);
        Assert.True(created.Succeeded);
        Assert.Equal("Stool|Lyon|45.75|4.85", await Sql.ScalarAsync(db, $"SELECT concat_ws('|', \"Name\", warehouse_city, \"Lat\", \"Lng\") FROM app.products WHERE \"Id\" = '{created.Id}'"));
        Assert.Equal(
            $"entities.product.create|entities.product|-|-|failed|-|invalid (price),entities.product.create|entities.product|-|-|succeeded|{created.Id}",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"values": {"price": 30, "status": "Active"}, "changed": ["name", "status", "price", "warehouse_city", "location"]}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'entities.product.create' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task Field_rules_and_annotations_fail_before_any_audit_entry_or_write()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllProduct));
        var (rows, product) = Service(scope, "product");

        var result = await rows.UpdateAsync(
            product,
            Lamp,
            new Dictionary<string, object?> { ["supplier_email"] = "not-an-address", ["warehouse_city"] = "berlin", ["price"] = -1m, ["name"] = null },
            null,
            null);

        Assert.Equal(AdminEntityWriteStatus.Invalid, result.Status);
        Assert.Equal(["name", "price", "supplier_email", "warehouse_city"], result.Errors.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Use a city name with a capital letter.", result.Errors["warehouse_city"]);
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task The_form_pages_render_with_their_permission_and_deny_without_it()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var editor = host.AdminCookie(await RoleRows.AdminWithAsync(db, AllProduct), mfa: true);
        var reader = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read"), mfa: true);

        var edit = await GetAsync(client, "/admin/entities/product/edit?id=" + Lamp, editor);
        var create = await GetAsync(client, "/admin/entities/product/new", editor);
        var detail = await GetAsync(client, "/admin/entities/product/details?id=" + Lamp, editor);
        var deniedEdit = await GetAsync(client, "/admin/entities/product/edit?id=" + Lamp, reader);
        var deniedNew = await GetAsync(client, "/admin/entities/product/new", reader);
        var hidden = await GetAsync(client, "/admin/entities/product/edit?id=" + TestShop.InternalProduct, editor);

        Assert.Contains("adminkit-entity-form", edit, StringComparison.Ordinal);
        Assert.Contains("value=\"Desk lamp\"", edit, StringComparison.Ordinal);
        Assert.Contains("supplier-secret", edit, StringComparison.Ordinal);
        Assert.Contains("adminkit-entity-input-location", create, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-entity-input-id", create, StringComparison.Ordinal);
        Assert.Contains("data-action=\"edit\"", detail, StringComparison.Ordinal);
        Assert.Contains("data-action=\"delete\"", detail, StringComparison.Ordinal);
        Assert.Contains("adminkit-route-denied", deniedEdit, StringComparison.Ordinal);
        Assert.DoesNotContain("Desk lamp", deniedEdit, StringComparison.Ordinal);
        Assert.Contains("adminkit-route-denied", deniedNew, StringComparison.Ordinal);
        Assert.Contains("The row was not found.", hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden prototype", hidden, StringComparison.Ordinal);
    }

    private static (IAdminEntityService Rows, AdminEntity Entity) Service(AsyncServiceScope scope, string key) =>
        (scope.ServiceProvider.GetRequiredService<IAdminEntityService>(), scope.ServiceProvider.GetRequiredService<AdminEntityCatalog>().Find(key)!);

    private static TestHostFactory Host(string db) => PipelineHost.Create("plain", connectionString: db, extra: EntityPageTests.Entities);

    /// <summary>A DI scope with a signed-in admin, as a circuit.</summary>
    private static AsyncServiceScope Circuit(TestHostFactory host, Guid adminId)
    {
        var scope = host.Services.CreateAsyncScope();
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, adminId.ToString()), new(AdminSessionClaims.AuthenticationMethod, AdminSessionClaims.Mfa)];
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        return scope;
    }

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
