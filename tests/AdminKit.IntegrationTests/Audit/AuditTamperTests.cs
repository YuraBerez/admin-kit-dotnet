using AdminKit.IntegrationTests.Infrastructure;

namespace AdminKit.IntegrationTests.Audit;

/// <summary>
/// Threat T11: the runtime role cannot change or remove audit entries, and the guard triggers
/// also stop the owner (one-role setup).
/// </summary>
public sealed class AuditTamperTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string InsufficientPrivilege = "42501";

    [Fact]
    public async Task Runtime_role_cannot_update_truncate_or_delete_a_new_entry()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await Sql.ExecAsync(db.Runtime, AuditDatabase.InsertSql);

        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, "UPDATE admin.audit_entries SET reason = 'changed'"));
        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, "TRUNCATE admin.audit_entries"));
        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, "DELETE FROM admin.audit_entries"));
        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries WHERE reason IS NULL"));
    }

    [Fact]
    public async Task Runtime_role_cannot_disable_or_drop_the_triggers()
    {
        var db = await AuditDatabase.CreateAsync(postgres);

        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, "ALTER TABLE admin.audit_entries DISABLE TRIGGER ALL"));
        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, "ALTER TABLE admin.audit_entries DISABLE TRIGGER audit_entries_delete"));
        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, "DROP TRIGGER audit_entries_delete ON admin.audit_entries"));
        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, "DROP FUNCTION admin.audit_entries_guard() CASCADE"));
        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, "SET session_replication_role = replica"));
        Assert.Equal(4L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM pg_trigger WHERE tgrelid = 'admin.audit_entries'::regclass AND tgenabled = 'O'"));
    }

    [Fact]
    public async Task Runtime_role_deletes_an_entry_older_than_90_days_only()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        var old = await db.InsertOldAsync(91);
        var recent = await db.InsertOldAsync(89);

        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Runtime, $"DELETE FROM admin.audit_entries WHERE id = {recent}"));
        Assert.Null(await AuditDatabase.ErrorOfAsync(db.Runtime, $"DELETE FROM admin.audit_entries WHERE id = {old}"));

        Assert.Equal(recent, await Sql.ScalarAsync(db.Superuser, "SELECT id FROM admin.audit_entries"));
    }

    [Fact]
    public async Task The_database_sets_the_time_and_the_id()
    {
        var db = await AuditDatabase.CreateAsync(postgres);

        await Sql.ExecAsync(db.Runtime, AuditDatabase.InsertSql.Replace(
            "(actor_kind,", "(occurred_at, actor_kind,", StringComparison.Ordinal).Replace(
            "VALUES ('system',", "VALUES (now() - interval '1 year', 'system',", StringComparison.Ordinal));

        Assert.Equal(true, await Sql.ScalarAsync(db.Superuser, "SELECT occurred_at > now() - interval '1 minute' FROM admin.audit_entries"));
        Assert.Equal("428C9", await AuditDatabase.ErrorOfAsync(db.Runtime, AuditDatabase.InsertSql.Replace(
            "(actor_kind,", "(id, actor_kind,", StringComparison.Ordinal).Replace("VALUES (", "VALUES (999, ", StringComparison.Ordinal)));
    }

    // OVERRIDING SYSTEM VALUE passes GENERATED ALWAYS; the insert trigger replaces the ID, so a
    // forged (future) ID cannot break the order or block the next inserts.
    [Fact]
    public async Task A_forged_id_with_overriding_system_value_is_replaced()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await Sql.ExecAsync(db.Runtime, AuditDatabase.InsertSql);
        var forged = AuditDatabase.InsertSql
            .Replace("(actor_kind,", "(id, actor_kind,", StringComparison.Ordinal)
            .Replace("VALUES (", "OVERRIDING SYSTEM VALUE VALUES (1000000, ", StringComparison.Ordinal);

        Assert.Null(await AuditDatabase.ErrorOfAsync(db.Runtime, forged));
        Assert.Null(await AuditDatabase.ErrorOfAsync(db.Runtime, forged));
        Assert.Null(await AuditDatabase.ErrorOfAsync(db.Runtime, AuditDatabase.InsertSql));

        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries WHERE id >= 1000000"));
        Assert.Equal(4L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries"));
        Assert.Equal(true, await Sql.ScalarAsync(db.Superuser,
            "SELECT bool_and(ordered) FROM (SELECT occurred_at >= lag(occurred_at, 1, '-infinity') OVER (ORDER BY id) AS ordered FROM admin.audit_entries) t"));
    }

    [Fact]
    public async Task A_second_grant_does_not_give_update_back()
    {
        var db = await AuditDatabase.CreateAsync(postgres);

        var again = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db.Owner), "admin-kit", "migrate", "--grant-to", db.RuntimeRole);

        Assert.Equal(0, again.ExitCode);
        Assert.Equal("t,t,f,t", await Sql.TablePrivilegesAsync(db.Superuser, db.RuntimeRole, "admin.audit_entries"));
        Assert.Equal(false, await Sql.ScalarAsync(db.Superuser, $"SELECT has_table_privilege('{db.RuntimeRole}', 'admin.audit_entries', 'TRUNCATE')"));
        Assert.Equal("t,t,t,t", await Sql.TablePrivilegesAsync(db.Superuser, db.RuntimeRole, "admin.settings"));
    }

    [Fact]
    public async Task One_role_setup_the_triggers_also_stop_the_owner()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await Sql.ExecAsync(db.Owner, AuditDatabase.InsertSql);

        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Owner, "UPDATE admin.audit_entries SET reason = 'changed'"));
        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Owner, "DELETE FROM admin.audit_entries"));
        Assert.Equal(InsufficientPrivilege, await AuditDatabase.ErrorOfAsync(db.Owner, "TRUNCATE admin.audit_entries"));
        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries"));
    }
}
