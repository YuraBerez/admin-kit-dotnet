using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Logging;

namespace AdminKit.IntegrationTests.Audit;

/// <summary>
/// The grant rejects a role that could disable the audit triggers, and the start checks the rights
/// of the runtime role on <c>admin.audit_entries</c>.
/// </summary>
public sealed class AuditRightsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Grant_to_a_member_of_the_owner_role_is_rejected_before_the_migration(bool inherit)
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var member = await postgres.CreateRoleAsync("member");
        await postgres.GrantMembershipAsync(owner, member, inherit);
        var db = await postgres.CreateDatabaseAsync(owner);

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, owner)), "admin-kit", "migrate", "--grant-to", member);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("member of the owner role", result.Error, StringComparison.Ordinal);
        Assert.False(await Sql.TableExistsAsync(db, "admin.__migrations_history"));
    }

    [Fact]
    public async Task Grant_to_a_member_of_the_schema_owner_is_rejected_after_an_earlier_migration()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var member = await postgres.CreateRoleAsync("member");
        await postgres.GrantMembershipAsync(owner, member);
        var db = await postgres.CreateDatabaseAsync(owner);
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, owner)), "admin-kit", "migrate")).ExitCode);

        // The superuser migrates now; the member is a member of the schema owner, not of the superuser.
        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate", "--grant-to", member);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("member of the owner role", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Grant_to_a_superuser_is_rejected()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var super = await postgres.CreateRoleAsync("super", superuser: true);
        var db = await postgres.CreateDatabaseAsync(owner);

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, owner)), "admin-kit", "migrate", "--grant-to", super);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("superuser", result.Error, StringComparison.Ordinal);
        Assert.False(await Sql.TableExistsAsync(db, "admin.__migrations_history"));
    }

    // On PostgreSQL 15 and earlier a CREATEROLE role can grant itself the owner role; rejected on
    // every version.
    [Fact]
    public async Task Grant_to_a_role_with_createrole_is_rejected()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var creator = await postgres.CreateRoleAsync("creator", createRole: true);
        var db = await postgres.CreateDatabaseAsync(owner);

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, owner)), "admin-kit", "migrate", "--grant-to", creator);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("CREATEROLE", result.Error, StringComparison.Ordinal);
        Assert.False(await Sql.TableExistsAsync(db, "admin.__migrations_history"));
    }

    [Fact]
    public async Task Runtime_role_with_createrole_starts_with_the_warning()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        var creator = await postgres.CreateRoleAsync("creator", createRole: true);
        await Sql.ExecAsync(db.Owner, $"GRANT USAGE ON SCHEMA admin TO \"{creator}\"; GRANT SELECT, INSERT ON admin.audit_entries TO \"{creator}\"");

        StartRuntimeHost(postgres.As(db.Superuser, creator), out var log);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("can disable the audit triggers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MigrationsGrantTo_a_member_of_the_owner_role_stops_the_start()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var member = await postgres.CreateRoleAsync("member");
        await postgres.GrantMembershipAsync(owner, member);
        var db = await postgres.CreateDatabaseAsync(owner);
        await using var factory = new TestHostFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = postgres.As(db, member),
            ["ConnectionStrings:AdminKitMigrations"] = postgres.As(db, owner),
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
            ["AdminKit:MigrationsGrantTo"] = member,
        });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient().Dispose());

        Assert.Contains("can disable the audit triggers", ex.Message, StringComparison.Ordinal);
        Assert.False(await Sql.TableExistsAsync(db, "admin.__migrations_history"));
    }

    [Fact]
    public async Task Runtime_role_without_insert_stops_the_start_with_the_grant_message()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await Sql.ExecAsync(db.Owner, $"REVOKE ALL ON admin.audit_entries FROM \"{db.RuntimeRole}\"");

        var ex = Assert.Throws<InvalidOperationException>(() => StartRuntimeHost(db.Runtime, out _));

        Assert.Contains("--grant-to <runtime-role>", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runtime_role_without_any_grant_stops_the_start_with_the_grant_message()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var runtime = await postgres.CreateRoleAsync("runtime");
        var db = await postgres.CreateDatabaseAsync(owner);
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, owner)), "admin-kit", "migrate")).ExitCode);

        var ex = Assert.Throws<InvalidOperationException>(() => StartRuntimeHost(postgres.As(db, runtime), out _));

        Assert.Contains("cannot write audit entries", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Separate_runtime_role_starts_without_a_warning()
    {
        var db = await AuditDatabase.CreateAsync(postgres);

        StartRuntimeHost(db.Runtime, out var log);

        Assert.DoesNotContain(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("audit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_role_setup_starts_with_the_warning()
    {
        var db = await AuditDatabase.CreateAsync(postgres);

        StartRuntimeHost(db.Owner, out var log);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("can disable the audit triggers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Runtime_role_that_is_a_member_of_the_owner_starts_with_the_warning()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        var member = await postgres.CreateRoleAsync("member");
        await postgres.GrantMembershipAsync(db.OwnerRole, member);

        StartRuntimeHost(postgres.As(db.Superuser, member), out var log);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("can disable the audit triggers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Runtime_role_with_update_starts_with_the_regrant_warning()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await Sql.ExecAsync(db.Owner, $"GRANT UPDATE ON admin.audit_entries TO \"{db.RuntimeRole}\"");

        StartRuntimeHost(db.Runtime, out var log);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("run the grant again", StringComparison.Ordinal));
    }

    // A host without start migrations on the runtime connection: only the audit check touches the database.
    private static void StartRuntimeHost(string runtime, out LogSink log)
    {
        using var factory = new TestHostFactory(new Dictionary<string, string?> { ["ConnectionStrings:AdminKit"] = runtime });
        log = factory.Log;
        factory.CreateClient().Dispose();
    }
}
