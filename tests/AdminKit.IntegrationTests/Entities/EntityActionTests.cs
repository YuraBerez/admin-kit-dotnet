using System.Net;
using System.Security.Claims;
using System.Text;
using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Modules;
using AdminKit.Security;
using AdminKit.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Entities;

/// <summary>
/// Row and bulk actions on entity rows, the deleted rows and the restore, and the CSV export over
/// the test host context in the schema <c>app</c> (docs/plans/entity-crud.md, sections 6.4, 9 and
/// 10). The product has a named soft-delete filter, a base scope that hides the internal product
/// and the host action <c>entities.product.retire</c>.
/// </summary>
public sealed class EntityActionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws('|', a.action, a.target_type, coalesce(a.target_id, '-'), coalesce(a.reason, '-'), r.outcome, coalesce(r.reason, '-')), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'entities.%'
        """;

    private static readonly string Lamp = TestShop.Lamp.ToString();
    private static readonly string Internal = TestShop.InternalProduct.ToString();
    private static readonly string Deleted = TestShop.DeletedProduct.ToString();

    [Fact]
    public async Task A_host_action_runs_only_for_rows_in_the_scope_and_audits_each_target()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.update"));
        var runner = scope.ServiceProvider.GetRequiredService<AdminActionRunner>();

        var bulk = await runner.RunBulkAsync<AdminEntityRef>("entities.product.retire", [new("product", Lamp), new("product", Internal), new("product", Deleted), new("product", "not-a-guid")], null);

        Assert.Equal([AdminActionStatus.Succeeded, AdminActionStatus.Failed, AdminActionStatus.Failed, AdminActionStatus.Failed], bulk.Runs.Select(r => r.Status));
        // In key order: the lamp (01, retired now), the deleted stool (de, seeded retired), the internal product (ff, unchanged).
        Assert.Equal("Retired|Retired|Active", await Sql.ScalarAsync(db, $"SELECT string_agg(\"Status\", '|' ORDER BY \"Id\") FROM app.products WHERE \"Id\" IN ('{Lamp}', '{Internal}', '{Deleted}')"));
        Assert.Equal(
            $"entities.product.retire|entities.product|{Lamp}|-|succeeded|-,"
            + $"entities.product.retire|entities.product|{Internal}|-|failed|not_found,"
            + $"entities.product.retire|entities.product|{Deleted}|-|failed|not_found,"
            + "entities.product.retire|entities.product|not-a-guid|-|failed|not_found",
            await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task Without_the_action_permission_or_read_nothing_runs_and_nothing_is_audited()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var noUpdate = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.product.read"));
        await using var noRead = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.product.update"));

        var first = await noUpdate.ServiceProvider.GetRequiredService<AdminActionRunner>().RunAsync("entities.product.retire", new AdminEntityRef("product", Lamp), null);
        var second = await noRead.ServiceProvider.GetRequiredService<AdminActionRunner>().RunAsync("entities.product.retire", new AdminEntityRef("product", Lamp), null);

        Assert.Equal(AdminActionStatus.Forbidden, first.Status);
        Assert.Equal(AdminActionStatus.Forbidden, second.Status);
        Assert.Equal("Active", await Sql.ScalarAsync(db, $"SELECT \"Status\" FROM app.products WHERE \"Id\" = '{Lamp}'"));
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task The_bulk_delete_soft_deletes_the_rows_in_scope_and_the_service_audits_each_with_the_title_only()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.delete"));

        var bulk = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunBulkAsync<AdminEntityRef>(
            "entities.product.delete", [new("product", Lamp), new("product", Internal), new("product", Deleted)], "duplicates");

        Assert.Equal([AdminActionStatus.Succeeded, AdminActionStatus.Failed, AdminActionStatus.Failed], bulk.Runs.Select(r => r.Status));
        Assert.Equal("true|true|false", await Sql.ScalarAsync(db, $"SELECT string_agg((\"DeletedAt\" IS NOT NULL)::text, '|' ORDER BY \"Id\") FROM app.products WHERE \"Id\" IN ('{Lamp}', '{Internal}', '{Deleted}')"));
        Assert.Equal(
            $"entities.product.delete|entities.product|{Lamp}|duplicates|succeeded|duplicates,"
            + $"entities.product.delete|entities.product|{Internal}|duplicates|failed|not_found,"
            + $"entities.product.delete|entities.product|{Deleted}|duplicates|failed|not_found",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal("""{"title": "Desk lamp"}""", await Sql.ScalarAsync(db, $"SELECT before::text FROM admin.audit_entries WHERE action = 'entities.product.delete' AND outcome = 'attempted' AND target_id = '{Lamp}'"));
    }

    [Fact]
    public async Task The_deleted_rows_list_only_deleted_rows_in_the_scope_and_restore_clears_the_member()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        _ = host.Services;
        await Sql.ExecAsync(db, $"UPDATE app.products SET \"DeletedAt\" = now() WHERE \"Id\" = '{Internal}'");
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.delete"));
        var (rows, product) = Service(scope);

        var deleted = await rows.SearchAsync(product, new AdminEntityQuery { Deleted = true });
        var runner = scope.ServiceProvider.GetRequiredService<AdminActionRunner>();
        var restored = await runner.RunAsync("entities.product.restore", new AdminEntityRef("product", Deleted), "by mistake");
        var notDeleted = await runner.RunAsync("entities.product.restore", new AdminEntityRef("product", Lamp), "by mistake");
        var outside = await runner.RunAsync("entities.product.restore", new AdminEntityRef("product", Internal), "by mistake");
        var after = await rows.SearchAsync(product, new AdminEntityQuery());

        Assert.Equal([Deleted], deleted.Rows.Select(r => r.Id));
        Assert.Equal(AdminActionStatus.Succeeded, restored.Status);
        Assert.Equal((AdminActionStatus.Failed, "EntityWriteNotFound"), (notDeleted.Status, notDeleted.Message));
        Assert.Equal(AdminActionStatus.Failed, outside.Status);
        Assert.Contains(Deleted, after.Rows.Select(r => r.Id));
        Assert.Equal(true, await Sql.ScalarAsync(db, $"SELECT \"DeletedAt\" IS NULL FROM app.products WHERE \"Id\" = '{Deleted}'"));
        Assert.Equal(
            $"entities.product.restore|entities.product|{Deleted}|by mistake|succeeded|by mistake,"
            + $"entities.product.restore|entities.product|{Lamp}|by mistake|failed|not_found,"
            + $"entities.product.restore|entities.product|{Internal}|by mistake|failed|not_found",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal("""{"title": "Old stool"}""", await Sql.ScalarAsync(db, $"SELECT before::text FROM admin.audit_entries WHERE action = 'entities.product.restore' AND outcome = 'attempted' AND target_id = '{Deleted}'"));
    }

    [Fact]
    public async Task The_deleted_rows_page_needs_the_delete_permission()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var editor = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.delete"), mfa: true);
        var reader = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.product.read"), mfa: true);

        var shown = await PageAsync(client, "/admin/entities/product?deleted=true", editor);
        var ignored = await PageAsync(client, "/admin/entities/product?deleted=true", reader);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.product.read"));
        var (rows, product) = Service(scope);

        Assert.Contains("Old stool", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("Desk lamp", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("Old stool", ignored, StringComparison.Ordinal);
        Assert.Contains("Desk lamp", ignored, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AdminForbiddenException>(() => rows.SearchAsync(product, new AdminEntityQuery { Deleted = true }));
    }

    [Fact]
    public async Task The_export_streams_the_csv_of_the_query_without_sensitive_members_and_audits_keys_only()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.export");
        var ticket = await TicketAsync(host, admin, new AdminEntityQuery
        {
            Search = "a",
            Filters = new Dictionary<string, AdminEntityFilterValue> { ["status"] = new(ProductStatus.Active) },
        });

        using var response = await client.GetAsync("/admin/entities/product/export?t=" + ticket, host.AdminCookie(admin, mfa: true));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType.CharSet);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Matches("^attachment; filename=\"product-\\d{8}T\\d{6}Z\\.csv\"$", response.Content.Headers.ContentDisposition!.ToString());
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var csv = Encoding.UTF8.GetString(bytes[3..]);
        Assert.Equal("Name,Status,Price,City,Updated at\r\nDesk lamp,On sale,25.50,Berlin,2026-12-01T09:00:00Z\r\n", csv);
        Assert.DoesNotContain("supplier-secret", csv, StringComparison.Ordinal);
        Assert.Equal("entities.product.export|entities.product|-|-|succeeded|-", await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"rows": 1, "columns": ["name", "status", "price", "warehouse_city", "updated_at"], "filters": ["status"]}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'entities.product.export' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task A_ticket_is_single_use_and_bound_to_the_session()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.export");
        var other = await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.export");
        var ticket = await TicketAsync(host, admin, new AdminEntityQuery());
        var stolen = await TicketAsync(host, admin, new AdminEntityQuery());

        using var first = await client.GetAsync("/admin/entities/product/export?t=" + ticket, host.AdminCookie(admin, mfa: true));
        using var again = await client.GetAsync("/admin/entities/product/export?t=" + ticket, host.AdminCookie(admin, mfa: true));
        using var foreign = await client.GetAsync("/admin/entities/product/export?t=" + stolen, host.AdminCookie(other, mfa: true));
        using var afterForeign = await client.GetAsync("/admin/entities/product/export?t=" + stolen, host.AdminCookie(admin, mfa: true));
        using var none = await client.GetAsync("/admin/entities/product/export", host.AdminCookie(admin, mfa: true));
        using var otherEntity = await client.GetAsync("/admin/entities/ledger_entry/export?t=" + await TicketAsync(host, admin, new AdminEntityQuery()), host.AdminCookie(admin, mfa: true));
        using var anonymous = await client.GetAsync("/admin/entities/product/export?t=" + await TicketAsync(host, admin, new AdminEntityQuery()));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, afterForeign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherEntity.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Equal(1L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.audit_entries WHERE action = 'entities.product.export' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task The_export_needs_an_mfa_session_and_the_permission_again_at_the_endpoint()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.export");
        var reader = await RoleRows.AdminWithAsync(db, "entities.product.read");

        await using (var noMfa = Circuit(host, admin, mfa: false))
        {
            var (rows, product) = Service(noMfa);
            var denied = await Assert.ThrowsAsync<AdminForbiddenException>(() => rows.PrepareExportAsync(product, new AdminEntityQuery()));
            Assert.Equal(AdminForbiddenReason.MfaRequired, denied.Reason);
        }

        using var withoutMfa = await client.GetAsync("/admin/entities/product/export?t=" + await TicketAsync(host, admin, new AdminEntityQuery()), host.AdminCookie(admin, mfa: false));
        var forged = host.Services.GetRequiredService<AdminEntityExportTickets>().Create("product", Principal(reader, mfa: true), new AdminEntityQuery())!;
        using var withoutExport = await client.GetAsync("/admin/entities/product/export?t=" + forged, host.AdminCookie(reader, mfa: true));

        // A session without two-factor sign-in does not reach the endpoint (the MFA rule of the admin).
        Assert.Equal(HttpStatusCode.Redirect, withoutMfa.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, withoutExport.StatusCode);
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task Text_cells_get_the_injection_prefix_and_numbers_keep_their_sign()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        await Sql.ExecAsync(db, "INSERT INTO app.products (\"Id\", \"Name\", \"Status\", \"Price\", \"Internal\", \"UpdatedAt\", warehouse_city) VALUES ('00000000-0000-0000-0000-0000000000aa', '=HYPERLINK(\"http://example.com\",\"x\")', 'Draft', -5, false, '2026-11-01T00:00:00Z', '@Rome'), ('00000000-0000-0000-0000-0000000000ab', '+1, cell', 'Draft', 1, false, '2026-11-02T00:00:00Z', '-Oslo'), ('00000000-0000-0000-0000-0000000000ac', 'x;=1+1', 'Draft', 2, false, '2026-11-03T00:00:00Z', 'Oslo')");
        var admin = await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.export");
        var ticket = await TicketAsync(host, admin, new AdminEntityQuery { Filters = new Dictionary<string, AdminEntityFilterValue> { ["status"] = new(ProductStatus.Draft) } });

        using var response = await client.GetAsync("/admin/entities/product/export?t=" + ticket, host.AdminCookie(admin, mfa: true));
        var csv = Encoding.UTF8.GetString((await response.Content.ReadAsByteArrayAsync())[3..]);

        Assert.Contains("\"'=HYPERLINK(\"\"http://example.com\"\",\"\"x\"\")\",Draft,-5.00,'@Rome,2026-11-01T00:00:00Z\r\n", csv, StringComparison.Ordinal);
        Assert.Contains("\"'+1, cell\",Draft,1.00,'-Oslo,2026-11-02T00:00:00Z\r\n", csv, StringComparison.Ordinal);
        Assert.Contains("\"x;'=1+1\",Draft,2.00,Oslo,2026-11-03T00:00:00Z\r\n", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_row_limit_cuts_the_file_and_the_audit_says_truncated()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("plain", connectionString: db, extra: new Dictionary<string, string?> { ["AdminKit:Entities"] = "true", ["AdminKit:EntityExportMaxRows"] = "2" });
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, "entities.product.read", "entities.product.export");

        using var response = await client.GetAsync("/admin/entities/product/export?t=" + await TicketAsync(host, admin, new AdminEntityQuery()), host.AdminCookie(admin, mfa: true));
        var csv = Encoding.UTF8.GetString((await response.Content.ReadAsByteArrayAsync())[3..]);

        Assert.Equal(3, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(
            """{"rows": 2, "columns": ["name", "status", "price", "warehouse_city", "updated_at"], "filters": [], "truncated": true}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'entities.product.export' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task The_bulk_delete_of_an_entity_with_a_handler_goes_through_the_handler_after_the_scope_guard()
    {
        const string Acme = "00000000-0000-0000-0000-00000000a001";
        const string Gone = "00000000-0000-0000-0000-00000000a0de";
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.supplier.read", "entities.supplier.delete"));
        var runner = scope.ServiceProvider.GetRequiredService<AdminActionRunner>();

        var kept = await runner.RunBulkAsync<AdminEntityRef>("entities.supplier.delete", [new("supplier", Acme)], "Keep");
        var bulk = await runner.RunBulkAsync<AdminEntityRef>("entities.supplier.delete", [new("supplier", Acme), new("supplier", Gone)], "duplicates");

        Assert.Equal((AdminActionStatus.Failed, "A supplier with open orders cannot be archived."), (kept.Runs[0].Status, kept.Runs[0].Message));
        Assert.Equal([AdminActionStatus.Succeeded, AdminActionStatus.Failed], bulk.Runs.Select(r => r.Status));
        Assert.Equal("EntityWriteNotFound", bulk.Runs[1].Message);
        Assert.Equal(true, await Sql.ScalarAsync(db, $"SELECT \"Archived\" FROM app.suppliers WHERE \"Id\" = '{Acme}'"));
        Assert.Equal(
            $"entities.supplier.delete|entities.supplier|{Acme}|Keep|failed|rejected,"
            + $"entities.supplier.delete|entities.supplier|{Acme}|duplicates|succeeded|duplicates,"
            + $"entities.supplier.delete|entities.supplier|{Gone}|duplicates|failed|not_found",
            await Sql.ScalarAsync(db, Pairs));
        Assert.DoesNotContain(scope.ServiceProvider.GetRequiredService<AdminModuleCatalog>().Actions, a => a.Action.Id == "entities.supplier.restore");
    }

    [Fact]
    public async Task The_export_shows_the_reference_text_through_the_target_scope_and_permission_with_the_injection_rule()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        await Sql.ExecAsync(db, "UPDATE app.suppliers SET \"Name\" = '=Acme' WHERE \"Id\" = '00000000-0000-0000-0000-00000000a001'");
        var withTarget = await RoleRows.AdminWithAsync(db, "entities.supplier_contact.read", "entities.supplier_contact.export", "entities.supplier.read");
        var withoutTarget = await RoleRows.AdminWithAsync(db, "entities.supplier_contact.read", "entities.supplier_contact.export");

        var shown = await CsvAsync(client, host, withTarget);
        var hidden = await CsvAsync(client, host, withoutTarget);

        // Bob's supplier is archived: outside the base scope of the supplier entity, so no text.
        Assert.Equal("Name,Supplier\r\nAnn,'=Acme\r\nBob,00000000-0000-0000-0000-00000000a0de\r\n", shown);
        Assert.Equal("Name,Supplier\r\nAnn,00000000-0000-0000-0000-00000000a001\r\nBob,00000000-0000-0000-0000-00000000a0de\r\n", hidden);

        static async Task<string> CsvAsync(HttpClient client, TestHostFactory host, Guid admin)
        {
            using var response = await client.GetAsync("/admin/entities/supplier_contact/export?t=" + await TicketAsync(host, admin, new AdminEntityQuery(), "supplier_contact"), host.AdminCookie(admin, mfa: true));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Encoding.UTF8.GetString((await response.Content.ReadAsByteArrayAsync())[3..]);
        }
    }

    private static async Task<string> TicketAsync(TestHostFactory host, Guid admin, AdminEntityQuery query, string entity = "product")
    {
        await using var scope = Circuit(host, admin);
        var (rows, found) = Service(scope, entity);
        return await rows.PrepareExportAsync(found, query);
    }

    private static (IAdminEntityService Rows, AdminEntity Entity) Service(AsyncServiceScope scope, string entity = "product") =>
        (scope.ServiceProvider.GetRequiredService<IAdminEntityService>(), scope.ServiceProvider.GetRequiredService<AdminEntityCatalog>().Find(entity)!);

    private static TestHostFactory Host(string db) => PipelineHost.Create("plain", connectionString: db, extra: EntityPageTests.Entities);

    /// <summary>The claims of <see cref="PipelineHost.AdminCookie(TestHostFactory, string, bool, DateTimeOffset?, DateTimeOffset?, DateTimeOffset?)"/> (stamp "stamp").</summary>
    private static ClaimsPrincipal Principal(Guid adminId, bool mfa)
    {
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, adminId.ToString()), new(AdminClaims.Stamp, "stamp"), new(AdminClaims.Amr, AdminClaims.Password)];
        if (mfa)
        {
            claims.Add(new Claim(AdminClaims.Amr, AdminClaims.Mfa));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme));
    }

    /// <summary>A DI scope with a signed-in admin, as a circuit.</summary>
    private static AsyncServiceScope Circuit(TestHostFactory host, Guid adminId, bool mfa = true)
    {
        var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(Principal(adminId, mfa));
        return scope;
    }

    private static async Task<string> PageAsync(HttpClient client, string url, string cookie)
    {
        using var response = await client.GetAsync(url, cookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
