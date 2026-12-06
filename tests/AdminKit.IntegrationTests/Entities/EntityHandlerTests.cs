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
/// The write hook <c>IAdminEntityHandler</c> (docs/plans/entity-crud.md, section 7) over the test
/// entity <c>supplier</c>: a domain entity with private setters, written through an application
/// service with one save per command (a Clean Architecture host). AdminKit validates, checks the
/// permission, applies the scope guard and audits; it never writes the entity itself. Also the
/// reference field of <c>ledger_line</c> (section 5.2): the picker search and the display text.
/// </summary>
public sealed class EntityHandlerTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws('|', a.action, coalesce(a.target_id, '-'), coalesce(a.reason, '-'), r.outcome, coalesce(r.target_id, '-'), r.reason), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'entities.%'
        """;

    private const string Archived = "00000000-0000-0000-0000-00000000a0de";

    private static readonly string[] AllSupplier = ["entities.supplier.read", "entities.supplier.create", "entities.supplier.update", "entities.supplier.delete"];

    private static readonly string Acme = TestShop.Acme.ToString();

    [Fact]
    public async Task An_update_goes_through_the_handler_with_the_admin_context_and_audits_the_values_of_two_reads()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var admin = await RoleRows.AdminWithAsync(db, AllSupplier);
        await using var scope = Circuit(host, admin);
        var (rows, supplier) = Service(scope, "supplier");

        var result = await rows.UpdateAsync(supplier, Acme, new Dictionary<string, object?> { ["name"] = "Acme Trading", ["email"] = null }, null, "rename");

        Assert.True(result.Succeeded, result.Status.ToString());
        Assert.Equal($"Acme Trading|-|{admin}", await Sql.ScalarAsync(db, $"SELECT concat_ws('|', \"Name\", coalesce(\"Email\", '-'), \"ChangedBy\") FROM app.suppliers WHERE \"Id\" = '{Acme}'"));
        Assert.Equal($"entities.supplier.update|{Acme}|rename|succeeded|{Acme}|rename", await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"values": {"name": "Acme"}, "changed": ["name", "email"]}""",
            await Sql.ScalarAsync(db, "SELECT before::text FROM admin.audit_entries WHERE action = 'entities.supplier.update' AND outcome = 'succeeded'"));
        Assert.Equal(
            """{"values": {"name": "Acme Trading"}, "changed": ["name", "email"]}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'entities.supplier.update' AND outcome = 'succeeded'"));
        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.audit_entries WHERE coalesce(before::text, '') || coalesce(after::text, '') LIKE '%example.com%'"));
    }

    [Fact]
    public async Task A_create_through_the_handler_returns_its_key_without_a_public_constructor()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllSupplier));
        var (rows, supplier) = Service(scope, "supplier");

        var result = await rows.CreateAsync(supplier, new Dictionary<string, object?> { ["name"] = "Globex", ["email"] = "sales@example.com" }, null);

        Assert.True(result.Succeeded, result.Status.ToString());
        Assert.Equal("Globex|sales@example.com", await Sql.ScalarAsync(db, $"SELECT concat_ws('|', \"Name\", \"Email\") FROM app.suppliers WHERE \"Id\" = '{result.Id}'"));
        Assert.Equal($"entities.supplier.create|-|-|succeeded|{result.Id}", await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"values": {"name": "Globex"}, "changed": ["name", "email"]}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'entities.supplier.create' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task A_domain_rule_gives_a_field_error_and_a_field_rule_stops_before_the_handler_and_the_audit()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllSupplier));
        var (rows, supplier) = Service(scope, "supplier");

        var rule = await rows.UpdateAsync(supplier, Acme, new Dictionary<string, object?> { ["name"] = "Blocked Co" }, null, null);
        var tooLong = await rows.UpdateAsync(supplier, Acme, new Dictionary<string, object?> { ["email"] = new string('a', 121) }, null, null);

        Assert.Equal(AdminEntityWriteStatus.Invalid, rule.Status);
        Assert.Equal("This name is blocked.", rule.Errors["name"]);
        Assert.Equal(AdminEntityWriteStatus.Invalid, tooLong.Status);
        Assert.Equal("Acme", await Sql.ScalarAsync(db, $"SELECT \"Name\" FROM app.suppliers WHERE \"Id\" = '{Acme}'"));
        Assert.Equal($"entities.supplier.update|{Acme}|-|failed|{Acme}|invalid (name)", await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task A_handler_that_throws_is_audited_as_failed_with_the_exception_type_and_the_call_fails()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllSupplier));
        var (rows, supplier) = Service(scope, "supplier");

        var update = await Assert.ThrowsAsync<AdminEntityException>(() => rows.UpdateAsync(supplier, Acme, new Dictionary<string, object?> { ["name"] = SupplierCommands.FailingName }, null, null));
        var create = await Assert.ThrowsAsync<AdminEntityException>(() => rows.CreateAsync(supplier, new Dictionary<string, object?> { ["name"] = SupplierCommands.FailingName }, null));

        Assert.False(update.TimedOut);
        Assert.IsType<InvalidOperationException>(create.InnerException);
        Assert.Equal("Acme", await Sql.ScalarAsync(db, $"SELECT \"Name\" FROM app.suppliers WHERE \"Id\" = '{Acme}'"));
        Assert.Equal(
            $"entities.supplier.update|{Acme}|-|failed|{Acme}|InvalidOperationException,entities.supplier.create|-|-|failed|-|InvalidOperationException",
            await Sql.ScalarAsync(db, Pairs));
    }

    [Theory]
    [InlineData(Archived)]
    [InlineData("00000000-0000-0000-0000-00000000abcd")]
    public async Task The_scope_guard_stops_a_handler_write_to_a_row_that_is_archived_or_unknown(string id)
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllSupplier));
        var (rows, supplier) = Service(scope, "supplier");
        var before = await Sql.ScalarAsync(db, "SELECT string_agg(concat_ws('|', \"Name\", \"Archived\", coalesce(\"ChangedBy\", '-')), ',' ORDER BY \"Id\") FROM app.suppliers");

        var update = await rows.UpdateAsync(supplier, id, new Dictionary<string, object?> { ["name"] = "Taken" }, null, null);
        var delete = await rows.DeleteAsync(supplier, id, "cleanup");

        Assert.Equal(AdminEntityWriteStatus.NotFound, update.Status);
        Assert.Equal(AdminEntityWriteStatus.NotFound, delete.Status);
        Assert.Equal(before, await Sql.ScalarAsync(db, "SELECT string_agg(concat_ws('|', \"Name\", \"Archived\", coalesce(\"ChangedBy\", '-')), ',' ORDER BY \"Id\") FROM app.suppliers"));
        Assert.Equal($"entities.supplier.update|{id}|-|failed|{id}|not_found,entities.supplier.delete|{id}|cleanup|failed|{id}|not_found", await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task A_delete_through_the_handler_can_be_rejected_and_else_archives_the_row_and_audits_the_title()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllSupplier));
        var (rows, supplier) = Service(scope, "supplier");

        var rejected = await rows.DeleteAsync(supplier, Acme, "Keep");
        var deleted = await rows.DeleteAsync(supplier, Acme, "duplicate");
        var list = await rows.SearchAsync(supplier, new AdminEntityQuery());

        Assert.Equal(AdminEntityWriteStatus.Rejected, rejected.Status);
        Assert.Equal("A supplier with open orders cannot be archived.", rejected.Message);
        Assert.True(deleted.Succeeded);
        Assert.Equal("true", await Sql.ScalarAsync(db, $"SELECT \"Archived\"::text FROM app.suppliers WHERE \"Id\" = '{Acme}'"));
        Assert.Empty(list.Rows);
        Assert.Equal($"entities.supplier.delete|{Acme}|Keep|failed|{Acme}|rejected,entities.supplier.delete|{Acme}|duplicate|succeeded|{Acme}|duplicate", await Sql.ScalarAsync(db, Pairs));
        Assert.Equal("""{"title": "Acme"}""", await Sql.ScalarAsync(db, "SELECT before::text FROM admin.audit_entries WHERE action = 'entities.supplier.delete' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task The_reference_picker_searches_the_target_rows_and_the_list_and_detail_show_the_display_text()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.ledger_line.read", "entities.ledger_line.update", "entities.ledger_entry.read"));
        var (rows, lines) = Service(scope, "ledger_line");

        var first = await rows.SearchReferenceAsync(lines, "ledger_entry_id", null);
        var search = await rows.SearchReferenceAsync(lines, "ledger_entry_id", "ENTRY 2");
        var escaped = await rows.SearchReferenceAsync(lines, "ledger_entry_id", "_");
        var list = await rows.SearchAsync(lines, new AdminEntityQuery());
        var detail = (await rows.FindAsync(lines, "1"))!;

        Assert.Equal(10, first.Count);
        Assert.Equal(new AdminEntityOption("1", "Entry 1"), first[0]);
        Assert.Equal(["Entry 2", "Entry 20", "Entry 21", "Entry 22", "Entry 23", "Entry 24", "Entry 25", "Entry 26", "Entry 27", "Entry 28"], search.Select(o => o.Display));
        Assert.Equal("2", search[0].Id);
        Assert.Empty(escaped);
        Assert.Equal(new AdminEntityDisplay(1, "Entry 1"), Assert.Single(list.Rows).Values[1]);
        Assert.Equal(new AdminEntityDisplay(1, "Entry 1"), Assert.Single(detail.Values));
    }

    [Fact]
    public async Task The_reference_picker_needs_create_or_update_and_the_form_page_shows_the_display_text()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.ledger_line.read"));
        var (rows, lines) = Service(scope, "ledger_line");
        using var client = host.Client();
        var editor = host.AdminCookie(await RoleRows.AdminWithAsync(db, "entities.ledger_line.read", "entities.ledger_line.update", "entities.ledger_entry.read"), mfa: true);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => rows.SearchReferenceAsync(lines, "ledger_entry_id", null));
        using var response = await client.GetAsync("/admin/entities/ledger_line/edit?id=1", editor);
        var edit = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("adminkit-entity-reference", edit, StringComparison.Ordinal);
        Assert.Contains("value=\"Entry 1\"", edit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_read_after_a_successful_handler_create_still_reports_and_audits_success()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllSupplier));
        var (rows, supplier) = Service(scope, "supplier");

        var result = await rows.CreateAsync(supplier, new Dictionary<string, object?> { ["name"] = SupplierCommands.UnreadableName }, null);

        Assert.True(result.Succeeded, result.Status.ToString());
        Assert.Equal(1L, await Sql.ScalarAsync(db, $"SELECT count(*) FROM app.suppliers WHERE \"Name\" = '{SupplierCommands.UnreadableName}'"));
        Assert.Equal($"entities.supplier.create|-|-|succeeded|{result.Id}", await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"changed": ["name"], "after_values": "unavailable"}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'entities.supplier.create' AND outcome = 'succeeded'"));
    }

    [Fact]
    public async Task A_field_without_a_setter_and_without_editable_is_shown_and_never_sent_to_the_handler()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var scope = Circuit(host, await RoleRows.AdminWithAsync(db, AllSupplier));
        var (rows, supplier) = Service(scope, "supplier");

        await Assert.ThrowsAsync<ArgumentException>(() => rows.UpdateAsync(supplier, Acme, new Dictionary<string, object?> { ["changed_by"] = "someone" }, null, null));

        Assert.False(supplier.Field("changed_by")!.CanWrite(create: false));
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task A_reference_to_a_registered_entity_uses_its_scope_and_needs_its_read_permission()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        await using var reader = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.supplier_contact.read", "entities.supplier_contact.update", "entities.supplier.read"));
        await using var blind = Circuit(host, await RoleRows.AdminWithAsync(db, "entities.supplier_contact.read", "entities.supplier_contact.update"));
        var (rows, contacts) = Service(reader, "supplier_contact");
        var (blindRows, blindContacts) = Service(blind, "supplier_contact");

        var choices = await rows.SearchReferenceAsync(contacts, "supplier_id", null);
        var list = await rows.SearchAsync(contacts, new AdminEntityQuery());
        var blindList = await blindRows.SearchAsync(blindContacts, new AdminEntityQuery());

        // The archived supplier is outside the base scope of the target: not offered, no display text.
        Assert.Equal([new AdminEntityOption(Acme, "Acme")], choices);
        Assert.Equal(
            [new AdminEntityDisplay(TestShop.Acme, "Acme"), new AdminEntityDisplay(Guid.Parse(Archived), null)],
            list.Rows.OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => r.Values[1]));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => blindRows.SearchReferenceAsync(blindContacts, "supplier_id", null));
        Assert.All(blindList.Rows, r => Assert.Null(Assert.IsType<AdminEntityDisplay>(r.Values[1]).Text));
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

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
