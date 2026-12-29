using AdminKit.Audit;
using AdminKit.Data;
using AdminKit.Database.Tests;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.SqlServer.IntegrationTests;

/// <summary>
/// The grant, the rights checks before the grant (O4) and at start (O6), and the audit guard as the
/// runtime user. Each right that can switch off the guard has its own case.
/// </summary>
[Collection(SqlServerTestGroup.Name)]
public sealed class SqlServerRightsTests(SqlServerServer server)
{
    public static TheoryData<string> OwnerRightPaths => new()
    {
        "GRANT ALTER ON OBJECT::admin.audit_entries TO {0};",
        "GRANT CONTROL ON OBJECT::admin.audit_entries TO {0};",
        "GRANT TAKE OWNERSHIP ON OBJECT::admin.audit_entries TO {0};",
        "GRANT ALTER ON SCHEMA::admin TO {0};",
        "GRANT CONTROL ON SCHEMA::admin TO {0};",
        "GRANT TAKE OWNERSHIP ON SCHEMA::admin TO {0};",
        "GRANT IMPERSONATE ON USER::dbo TO {0};",
        "GRANT CONTROL ON DATABASE::CURRENT TO {0};".Replace("CURRENT", "[$db]", StringComparison.Ordinal),
        "GRANT ALTER ANY SCHEMA TO {0};",
        "GRANT ALTER ANY ROLE TO {0};",
        "GRANT ALTER ANY USER TO {0};",
        "ALTER ROLE db_owner ADD MEMBER {0};",
        "ALTER ROLE db_ddladmin ADD MEMBER {0};",
        "ALTER ROLE db_securityadmin ADD MEMBER {0};",
    };

    [Fact]
    public async Task Grant_gives_a_runtime_user_the_data_rights_without_owner_rights()
    {
        var (host, runtime) = await MigratedWithGrantAsync();
        using (host)
        {
            var rights = await RightsAsync(SqlServerServer.As(host.ConnectionString, runtime));

            Assert.Equal(new AdminAuditRights(Exists: true, CanInsert: true, CanUpdate: false, OwnerRights: false), rights);
        }
    }

    [Fact]
    public async Task Grant_gives_the_runtime_user_select_insert_and_update_on_the_mcp_tokens()
    {
        var (host, runtime) = await MigratedWithGrantAsync();
        using (host)
        {
            var admin = await host.CreateAdminAsync();
            var asRuntime = SqlServerServer.As(host.ConnectionString, runtime);
            var id = Guid.CreateVersion7();

            await SqlServerServer.ExecuteAsync(asRuntime, $"""
                INSERT INTO admin.mcp_tokens (id, admin_id, name, token_hash, prefix, security_stamp, read_only, created_at, expires_at)
                VALUES ('{id}', '{admin}', 'Agent', 0x{new string('a', 64)}, 'akmcp_abcdef', 'stamp', 1, SYSDATETIMEOFFSET(), DATEADD(day, 7, SYSDATETIMEOFFSET()))
                """);
            await SqlServerServer.ExecuteAsync(asRuntime, $"UPDATE admin.mcp_tokens SET last_used_at = SYSDATETIMEOFFSET() WHERE id = '{id}'");
            await SqlServerServer.ExecuteAsync(asRuntime, $"SELECT name FROM admin.mcp_tokens WHERE id = '{id}'");

            await using var context = await host.ContextAsync();
            Assert.NotNull((await context.McpTokens.AsNoTracking().SingleAsync(t => t.Id == id)).LastUsedAt);
        }
    }

    [Fact]
    public async Task Runtime_user_cannot_update_truncate_or_block_the_audit_log()
    {
        var (host, runtime) = await MigratedWithGrantAsync();
        using (host)
        {
            var id = await host.InUnitAsync((_, ct) => host.Get<AdminAuditWriter>().WriteAsync(AdminActor.System("test"), new AdminAuditEntry("tests.guard", "test", TargetId: null), null, "c", ct));
            var asRuntime = SqlServerServer.As(host.ConnectionString, runtime);

            var update = await Assert.ThrowsAsync<SqlException>(() => SqlServerServer.ExecuteAsync(asRuntime, $"UPDATE admin.audit_entries SET reason = 'x' WHERE id = {id}"));
            var delete = await Assert.ThrowsAsync<SqlException>(() => SqlServerServer.ExecuteAsync(asRuntime, $"DELETE FROM admin.audit_entries WHERE id = {id}"));
            var truncate = await Assert.ThrowsAsync<SqlException>(() => SqlServerServer.ExecuteAsync(asRuntime, "TRUNCATE TABLE admin.audit_entries"));
            var guardRow = await Assert.ThrowsAsync<SqlException>(() => SqlServerServer.ExecuteAsync(asRuntime, $"INSERT INTO admin.audit_truncate_guard (audit_id) VALUES ({id})"));
            var history = await Assert.ThrowsAsync<SqlException>(() => SqlServerServer.ExecuteAsync(asRuntime, "DELETE FROM admin.__migrations_history"));

            Assert.Equal(AdminDbError.Guard, AdminDbErrors.Classify(update));
            Assert.Equal(SqlServerDialect.GuardError, delete.Number);
            Assert.Equal(AdminDbError.Guard, AdminDbErrors.Classify(guardRow));
            Assert.NotEqual(0, truncate.Number);
            Assert.Equal(229, history.Number);
        }
    }

    [Fact]
    public async Task Owner_cannot_truncate_the_audit_log_either()
    {
        using var host = await DatabaseHost.CreateAsync(server.Snapshot);

        var truncate = await Assert.ThrowsAsync<SqlException>(() => SqlServerServer.ExecuteAsync(host.ConnectionString, "TRUNCATE TABLE admin.audit_entries"));

        Assert.Equal(4712, truncate.Number);
    }

    [Theory]
    [MemberData(nameof(OwnerRightPaths))]
    public async Task A_right_that_can_switch_off_the_guard_is_refused_by_the_grant_and_reported_at_start(string right)
    {
        var (host, runtime) = await MigratedWithGrantAsync();
        using (host)
        {
            var database = new SqlConnectionStringBuilder(host.ConnectionString).InitialCatalog;
            await SqlServerServer.ExecuteAsync(host.ConnectionString, string.Format(System.Globalization.CultureInfo.InvariantCulture, right.Replace("[$db]", $"[{database}]", StringComparison.Ordinal), $"[{runtime}]"));

            var rights = await RightsAsync(SqlServerServer.As(host.ConnectionString, runtime));
            var refused = await Assert.ThrowsAsync<GrantRoleRejectedException>(() => SqlServerDialect.Instance.CheckRuntimeRoleAsync(host.ConnectionString, runtime, CancellationToken.None));

            Assert.True(rights.OwnerRights, right);
            Assert.Contains(runtime, refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Impersonation_of_the_migration_user_is_refused()
    {
        var owner = await server.Snapshot.CreateDatabaseAsync();
        var migration = await server.CreateUserAsync(owner, "mig", "ALTER ROLE db_owner ADD MEMBER {0};");
        var runtime = await server.CreateUserAsync(owner, "run", $"GRANT IMPERSONATE ON USER::[{migration}] TO {{0}};");

        var refused = await Assert.ThrowsAsync<GrantRoleRejectedException>(() =>
            SqlServerDialect.Instance.CheckRuntimeRoleAsync(SqlServerServer.As(owner, migration), runtime, CancellationToken.None));

        Assert.Contains("impersonate", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migration_user_itself_and_an_unknown_user_are_refused()
    {
        using var host = await DatabaseHost.CreateAsync(server.Snapshot);
        var migration = await server.CreateUserAsync(host.ConnectionString, "mig", "ALTER ROLE db_owner ADD MEMBER {0};");

        var self = await Assert.ThrowsAsync<GrantRoleRejectedException>(() =>
            SqlServerDialect.Instance.CheckRuntimeRoleAsync(SqlServerServer.As(host.ConnectionString, migration), migration, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlServerDialect.Instance.CheckRuntimeRoleAsync(host.ConnectionString, "nobody", CancellationToken.None));

        Assert.Contains("migration user", self.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dbo")]
    [InlineData("PUBLIC")]
    [InlineData("guest")]
    [InlineData("sys")]
    [InlineData("INFORMATION_SCHEMA")]
    [InlineData("public")]
    [InlineData("db_owner")]
    [InlineData("u23456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789")]
    public async Task Built_in_principals_and_over_length_names_are_a_usage_error(string role)
    {
        using var host = await DatabaseHost.CreateAsync(server.Snapshot, migrate: false);

        var (code, error) = await host.RunAsync("migrate", "--grant-to", role);

        Assert.Equal(2, code);
        Assert.Contains($"'{role}'", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_check_with_the_owner_reports_owner_rights()
    {
        using var host = await DatabaseHost.CreateAsync(server.Snapshot);

        var rights = await RightsAsync(host.ConnectionString);

        Assert.True(rights.Exists && rights.CanInsert && rights.OwnerRights);
    }

    [Fact]
    public async Task Start_check_of_a_user_without_the_grant_stops_the_start()
    {
        using var host = await DatabaseHost.CreateAsync(server.Snapshot);
        var runtime = await server.CreateUserAsync(host.ConnectionString, "run");
        using var runtimeHost = DatabaseHost.Build(server.Snapshot, SqlServerServer.As(host.ConnectionString, runtime));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IAdminAuditStartCheck>(runtimeHost.Services).CheckAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Key_strings_are_case_sensitive()
    {
        using var host = await DatabaseHost.CreateAsync(server.Snapshot);

        foreach (var key in new[] { "Admin.Read", "admin.read" })
        {
            await host.InUnitAsync(async (c, ct) =>
            {
                c.Settings.Add(new AdminSetting { Key = key, Value = "{}", UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "system:test" });
                return await c.SaveChangesAsync(ct);
            });
        }

        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.Settings.CountAsync(s => s.Key == "admin.read"));
    }

    private async Task<(DatabaseHost Host, string Runtime)> MigratedWithGrantAsync()
    {
        var host = await DatabaseHost.CreateAsync(server.Snapshot, migrate: false);
        var runtime = await server.CreateUserAsync(host.ConnectionString, "run");
        await host.Get<AdminKitMigrator>().MigrateAsync(runtime, CancellationToken.None);
        return (host, runtime);
    }

    private static async Task<AdminAuditRights> RightsAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        return await SqlServerDialect.Instance.ReadAuditRightsAsync(connection, CancellationToken.None);
    }
}
