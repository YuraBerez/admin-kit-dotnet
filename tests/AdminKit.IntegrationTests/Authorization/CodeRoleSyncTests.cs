using System.Net;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Security;
using AdminKit.TestModule;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.IntegrationTests.Authorization;

/// <summary>Code roles (<c>o.AddRole</c>): the sync on a real database, on start, by the CLI and lazily.</summary>
public sealed class CodeRoleSyncTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Read = TestModulePermissions.Read;
    private const string Secret = TestModulePermissions.Secret;

    [Fact]
    public async Task The_sync_inserts_a_code_role_and_a_second_sync_writes_nothing()
    {
        var db = await MigratedAsync();
        using var host = Host(db, o => o.AddRole("Support", Secret, Read));

        var first = await SyncAsync(host);
        var inserted = await RoleAsync(db, "Support");
        var second = await SyncAsync(host);

        Assert.Equal((1, 0, 0), (first.Inserted, first.Updated, first.Removed));
        Assert.Empty(first.Conflicts);
        Assert.Equal(AdminRoleKinds.Code, inserted.Kind);
        Assert.Equal("system:role-sync", inserted.UpdatedBy);
        Assert.Equal(1, inserted.Version);
        Assert.Equal([Read, Secret], inserted.Permissions);
        Assert.Null(inserted.CodeRemovedAt);
        Assert.True(second.IsEmpty);
        Assert.Equal(inserted, await RoleAsync(db, "Support"));
    }

    [Fact]
    public async Task A_changed_code_role_gets_the_permissions_of_the_code()
    {
        var db = await MigratedAsync();
        using (var before = Host(db, o => o.AddRole("Support", Read, Secret)))
        {
            await SyncAsync(before);
        }

        using var after = Host(db, o => o.AddRole("support", Read));
        var result = await SyncAsync(after);

        var role = await RoleAsync(db, "Support");
        Assert.Equal(1, result.Updated);
        Assert.Equal("support", role.Name);
        Assert.Equal([Read], role.Permissions);
        Assert.Equal(2, role.Version);
    }

    [Fact]
    public async Task A_role_removed_from_code_gives_no_access_keeps_its_assignments_and_comes_back()
    {
        var db = await MigratedAsync();
        var adminId = Guid.NewGuid();
        using (var declared = Host(db, o => o.AddRole("Support", Read)))
        {
            await SyncAsync(declared);
            await RoleRows.AssignAsync(db, adminId, (await RoleAsync(db, "Support")).Id);
            Assert.True(await CanAsync(declared, adminId, Read));
        }

        using (var removed = Host(db))
        {
            Assert.Equal(1, (await SyncAsync(removed)).Removed);
            var role = await RoleAsync(db, "Support");
            Assert.NotNull(role.CodeRemovedAt);
            Assert.Empty(role.Permissions);
            Assert.Equal(2, role.Version);
            Assert.Equal(1L, await Sql.ScalarAsync(db, $"SELECT count(*) FROM admin.admin_roles WHERE admin_id = '{adminId}'"));
            Assert.False(await CanAsync(removed, adminId, Read));

            // A second sync does not mark it again.
            Assert.True((await SyncAsync(removed)).IsEmpty);
        }

        using var back = Host(db, o => o.AddRole("Support", Read));
        Assert.Equal(1, (await SyncAsync(back)).Updated);
        var restored = await RoleAsync(db, "Support");
        Assert.Null(restored.CodeRemovedAt);
        Assert.Equal([Read], restored.Permissions);
        Assert.True(await CanAsync(back, adminId, Read));
    }

    [Fact]
    public async Task A_code_role_with_the_name_of_a_custom_role_is_skipped_and_logged()
    {
        var db = await MigratedAsync();
        var customId = await RoleRows.CreateCustomAsync(db, Secret);
        await Sql.ExecAsync(db, "UPDATE admin.roles SET name = 'support', normalized_name = 'SUPPORT' WHERE id = @p0", customId);
        var custom = await RoleAsync(db, "Support");
        var log = new LogSink();
        using var host = Host(db, o => o.AddRole("Support", Read), log);

        var result = await SyncAsync(host);
        await SyncAsync(host);

        Assert.Equal(["Support"], result.Conflicts);
        Assert.Equal(custom, await RoleAsync(db, "Support"));
        Assert.Equal(2, log.Entries.Count(e => e.Level == LogLevel.Error && e.Message.Contains("'Support'", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Hosts_that_sync_at_the_same_time_give_one_result_without_errors()
    {
        var db = await MigratedAsync();
        var hosts = Enumerable.Range(0, 6).Select(_ => Host(db, o => o.AddRole("Support", Read).AddRole("Auditor", Secret))).ToList();
        try
        {
            var results = await Task.WhenAll(hosts.Select(h => Task.Run(() => SyncAsync(h))));

            Assert.Equal(2, results.Sum(r => r.Inserted));
            Assert.All(results, r => Assert.Equal(0, r.Updated));
            Assert.Equal(2L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.roles WHERE kind = 'code'"));
            Assert.Equal(2L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.role_permissions"));
        }
        finally
        {
            hosts.ForEach(h => h.Dispose());
        }
    }

    [Fact]
    public async Task Admin_kit_migrate_syncs_the_code_roles()
    {
        var db = await postgres.CreateDatabaseAsync();
        using var host = Host(db, o => o.AddRole("Support", Read));

        var result = await AdminKitHosts.RunAsync(host, TestInput.None, "admin-kit", "migrate");

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Contains("code roles", result.Output, StringComparison.Ordinal);
        Assert.Equal([Read], (await RoleAsync(db, "Support")).Permissions);
    }

    [Fact]
    public async Task Admin_kit_migrate_reports_a_name_clash_and_succeeds()
    {
        var db = await MigratedAsync();
        var customId = await RoleRows.CreateCustomAsync(db);
        await Sql.ExecAsync(db, "UPDATE admin.roles SET name = 'Support', normalized_name = 'SUPPORT' WHERE id = @p0", customId);
        using var host = Host(db, o => o.AddRole("Support", Read));

        var result = await AdminKitHosts.RunAsync(host, TestInput.None, "admin-kit", "migrate");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("'Support'", result.Error, StringComparison.Ordinal);
        Assert.Equal(AdminRoleKinds.Custom, (await RoleAsync(db, "Support")).Kind);
    }

    [Fact]
    public async Task Admin_kit_migrate_with_an_unknown_permission_fails_before_it_migrates()
    {
        var db = await postgres.CreateDatabaseAsync();
        using var host = Host(db, o => o.AddRole("Support", "orders.refund"));

        var result = await AdminKitHosts.RunAsync(host, TestInput.None, "admin-kit", "migrate");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("'orders.refund'", result.Error, StringComparison.Ordinal);
        Assert.False(await Sql.TableExistsAsync(db, "admin.roles"));
    }

    [Fact]
    public async Task Migrations_on_start_sync_the_code_roles_before_the_first_request()
    {
        var db = await postgres.CreateDatabaseAsync();
        await using var factory = new TestHostFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = db,
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
            ["AdminKit:TestModule"] = "true",
            ["AdminKit:CodeRoles:Support"] = $"{Read},{Secret}",
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/test/settings-count", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([Read, Secret], (await RoleAsync(db, "Support")).Permissions);
    }

    [Fact]
    public async Task The_first_check_syncs_lazily()
    {
        var db = await MigratedAsync();
        var adminId = Guid.NewGuid();
        using (var first = Host(db, o => o.AddRole("Support", Read)))
        {
            await SyncAsync(first);
            await RoleRows.AssignAsync(db, adminId, (await RoleAsync(db, "Support")).Id);
        }

        // A new process with a changed code role: the first check syncs, then grants the new set.
        using var host = Host(db, o => o.AddRole("Support", Read, Secret));

        Assert.True(await CanAsync(host, adminId, Read));
        Assert.Equal([Read, Secret], (await RoleAsync(db, "Support")).Permissions);
    }

    [Fact]
    public async Task A_lazy_sync_started_in_a_unit_that_rolls_back_stays_committed()
    {
        var db = await MigratedAsync();
        var adminId = await RoleRows.AdminWithAsync(db, Read);
        using var host = Host(db, o => o.AddRole("Support", Read));
        using var scope = Scope(host, adminId);
        var authorization = scope.ServiceProvider.GetRequiredService<IAdminAuthorization>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Services.GetRequiredService<IAdminUnitOfWork>().ExecuteAsync<bool>(async ct =>
        {
            Assert.True(await authorization.HasPermissionAsync(Read, ct));
            throw new InvalidOperationException("the outer work failed");
        }));

        Assert.Equal(AdminRoleKinds.Code, (await RoleAsync(db, "Support")).Kind);
    }

    [Fact]
    public async Task Rolling_deploy_an_old_process_does_not_restore_its_roles_after_the_new_migrate()
    {
        var db = await MigratedAsync();
        var adminId = Guid.NewGuid();
        using (var previousDeploy = Host(db, o => o.AddRole("Support", Read, Secret)))
        {
            await SyncAsync(previousDeploy);
            await RoleRows.AssignAsync(db, adminId, (await RoleAsync(db, "Support")).Id);
        }

        // An old instance is running (its sync service was created at its start) but has had no check yet.
        var log = new LogSink();
        using var oldInstance = Host(db, o => o.AddRole("Support", Read, Secret), log);
        _ = oldInstance.Services.GetRequiredService<AdminCodeRoleSync>();
        await Task.Delay(TimeSpan.FromMilliseconds(20));

        // The deploy step of the new version narrows the role.
        using (var migrate = Host(db, o => o.AddRole("Support", Read)))
        {
            Assert.Equal(0, (await AdminKitHosts.RunAsync(migrate, TestInput.None, "admin-kit", "migrate")).ExitCode);
        }

        // The old instance's first check reads the new roles and writes nothing.
        Assert.True(await CanAsync(oldInstance, adminId, Read));
        Assert.False(await CanAsync(oldInstance, adminId, Secret));
        Assert.True((await SyncAsync(oldInstance)).Skipped);
        var role = await RoleAsync(db, "Support");
        Assert.Equal([Read], role.Permissions);
        Assert.Equal(2, role.Version);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Category == typeof(AdminCodeRoleSync).FullName);
    }

    [Fact]
    public async Task A_process_that_starts_after_the_last_sync_writes_its_roles()
    {
        var db = await MigratedAsync();
        using (var migrate = Host(db, o => o.AddRole("Support", Read)))
        {
            Assert.Equal(0, (await AdminKitHosts.RunAsync(migrate, TestInput.None, "admin-kit", "migrate")).ExitCode);
        }

        using var later = Host(db, o => o.AddRole("Support", Read, Secret));
        var result = await SyncAsync(later);

        Assert.False(result.Skipped);
        Assert.Equal([Read, Secret], (await RoleAsync(db, "Support")).Permissions);
        Assert.Equal(1L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.code_role_sync"));
    }

    [Fact]
    public async Task Checks_wait_for_a_running_sync_outside_and_inside_a_unit()
    {
        var db = await MigratedAsync();
        var adminId = Guid.NewGuid();
        using (var first = Host(db, o => o.AddRole("Support", Read)))
        {
            await SyncAsync(first);
            await RoleRows.AssignAsync(db, adminId, (await RoleAsync(db, "Support")).Id);
        }

        using var host = Host(db, o => o.AddRole("Support", Read));
        using var scope = Scope(host, adminId);
        var authorization = scope.ServiceProvider.GetRequiredService<IAdminAuthorization>();
        var unitOfWork = host.Services.GetRequiredService<IAdminUnitOfWork>();

        // Another host holds the sync lock, so this host's first sync waits for it.
        await using var other = new Npgsql.NpgsqlConnection(db);
        await other.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync();
        await using (var command = new Npgsql.NpgsqlCommand($"SELECT pg_advisory_xact_lock({AdminCodeRoleSync.LockKey})", other, transaction))
        {
            await command.ExecuteNonQueryAsync();
        }

        var view = Task.Run(() => CanAsync(host, adminId, Read));
        var write = Task.Run(() => unitOfWork.ExecuteAsync(async ct =>
        {
            await authorization.EnsurePermissionAsync(Read, ct);
            return true;
        }));
        await Task.Delay(300);
        Assert.False(view.IsCompleted);
        Assert.False(write.IsCompleted);
        await transaction.CommitAsync();

        Assert.True(await view);
        Assert.True(await write);
    }

    [Fact]
    public async Task A_check_in_a_unit_that_blocks_the_sync_goes_on_after_the_wait_limit_without_a_deadlock()
    {
        var db = await MigratedAsync();
        var adminId = await RoleRows.AdminWithAsync(db, Read);
        using var host = Host(db, o => o.AddRole("Support", Read));
        using var scope = Scope(host, adminId);
        var authorization = scope.ServiceProvider.GetRequiredService<IAdminAuthorization>();
        var unitOfWork = host.Services.GetRequiredService<AdminUnitOfWork>();
        var factory = host.Services.GetRequiredService<AdminDbContextFactory>();

        // The unit has an open insert of a role with the code role's name; the sync's insert waits on it.
        var started = DateTime.UtcNow;
        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.ExecuteAsync<bool>(async ct =>
        {
            await using var context = await factory.CreateAsync(ct);
            context.Roles.Add(new AdminRole
            {
                Id = Guid.NewGuid(),
                Name = "Support",
                NormalizedName = "SUPPORT",
                Kind = AdminRoleKinds.Custom,
                UpdatedBy = "system:test",
                Version = 1,
            });
            await context.SaveChangesAsync(ct);
            Assert.True(await authorization.HasPermissionAsync(Read, ct));
            throw new InvalidOperationException("roll back");
        }));

        Assert.InRange(DateTime.UtcNow - started, AdminCodeRoleSync.WaitLimit, TimeSpan.FromSeconds(30));

        // The rollback frees the name; the sync that waited completes.
        var result = await host.Services.GetRequiredService<AdminCodeRoleSync>().SyncAsync(CancellationToken.None);
        Assert.Empty(result.Conflicts);
        Assert.Equal(AdminRoleKinds.Code, (await RoleAsync(db, "Support")).Kind);
    }

    [Fact]
    public async Task A_failed_lazy_sync_is_logged_and_runs_again_on_the_next_check()
    {
        var db = await postgres.CreateDatabaseAsync();
        var log = new LogSink();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var host = Host(db, o => o.AddRole("Support", Read), log, time);
        var sync = host.Services.GetRequiredService<AdminCodeRoleSync>();

        Assert.False(await sync.EnsureSyncedAsync(CancellationToken.None));
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Category == typeof(AdminCodeRoleSync).FullName);

        await host.Services.GetRequiredService<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None);

        // The next try waits for the back-off.
        time.Advance(AdminCodeRoleSync.RetryDelay - TimeSpan.FromSeconds(1));
        Assert.False(await sync.EnsureSyncedAsync(CancellationToken.None));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await sync.EnsureSyncedAsync(CancellationToken.None));
        Assert.Equal([Read], (await RoleAsync(db, "Support")).Permissions);
    }

    private async Task<string> MigratedAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }

    private static IHost Host(string db, Action<AdminKitOptions>? configure = null, LogSink? log = null, TimeProvider? time = null) => AdminKitHosts.Build(
        o =>
        {
            o.UseNpgsql(db);
            configure?.Invoke(o);
        },
        services =>
        {
            if (time is not null)
            {
                services.AddSingleton(time);
            }

            if (log is not null)
            {
                services.AddLogging(b => b.AddProvider(log));
            }

            services.AddSingleton(new Hosting.AdminKitTestModule(typeof(ModuleReadPage).Assembly,
            [
                new AdminPermissionDefinition(Read, "module", "Read module data"),
                new AdminPermissionDefinition(Secret, "module", "Secret module data"),
            ]));
        });

    private static Task<AdminCodeRoleSyncResult> SyncAsync(IHost host) =>
        host.Services.GetRequiredService<AdminCodeRoleSync>().SyncAsync(CancellationToken.None);

    /// <summary>A check outside a unit of work, as a page render does.</summary>
    private static async Task<bool> CanAsync(IHost host, Guid adminId, string permission)
    {
        using var scope = Scope(host, adminId);
        return await scope.ServiceProvider.GetRequiredService<IAdminAuthorization>().HasPermissionAsync(permission);
    }

    private static IServiceScope Scope(IHost host, Guid adminId)
    {
        var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, adminId.ToString())], AdminKitAuthentication.Scheme)));
        return scope;
    }

    private static async Task<RoleRow> RoleAsync(string db, string name)
    {
        await using var connection = new Npgsql.NpgsqlConnection(db);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("""
            SELECT r.id, r.name, r.kind, r.version, r.updated_by, r.updated_at, r.code_removed_at,
                   coalesce(array_agg(p.permission ORDER BY p.permission) FILTER (WHERE p.permission IS NOT NULL), '{}')
            FROM admin.roles r LEFT JOIN admin.role_permissions p ON p.role_id = r.id
            WHERE r.normalized_name = upper(@name)
            GROUP BY r.id
            """, connection);
        command.Parameters.AddWithValue("name", name);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), $"No role '{name}'.");
        return new RoleRow(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetString(4),
            reader.GetFieldValue<DateTimeOffset>(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            new PermissionList(reader.GetFieldValue<string[]>(7)));
    }

    private sealed record RoleRow(Guid Id, string Name, string Kind, int Version, string UpdatedBy, DateTimeOffset UpdatedAt, DateTimeOffset? CodeRemovedAt, PermissionList Permissions);

    /// <summary>A permission list with value equality, so two role rows compare by their content.</summary>
    private sealed class PermissionList(string[] items) : List<string>(items)
    {
        public override bool Equals(object? obj) => obj is PermissionList other && this.SequenceEqual(other);

        public override int GetHashCode() => Count;
    }
}
