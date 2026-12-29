using AdminKit.Audit;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.FeatureFlags;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Database.Tests;

/// <summary>
/// An upgrade from a released schema on one provider. A shipped migration never changes, so the
/// schema of a release is the current migrations up to the last migration of that release. The test
/// applies them up to that point, writes rows into every table that exists there, applies the rest
/// and reads the rows back through the current services. A table of the current model that the old
/// schema has not (for example the dashboard layout of 0.6.0) gets its rows after the upgrade.
/// </summary>
/// <remarks>
/// The rows go in through the current entities. When a later migration changes an old table, the
/// insert at the old point fails: then write that table with SQL for the old columns (the fallback).
/// A shipped migration must not change: <c>ShippedMigrationsTests</c> pins its hash.
/// </remarks>
public abstract class UpgradeSuite(IAdminDatabase database)
{
    private static readonly AdminActor Actor = AdminActor.System("test");

    // 0.3.0 shipped PostgreSQL only: SQL Server and SQLite have no "Audit" migration (their first
    // migration already has the audit table). Each provider class declares its own 0.3.0 test: it
    // runs on PostgreSQL and is reported as skipped on the other two.
    [Fact]
    public Task Rows_of_the_0_5_2_schema_survive_the_upgrade_and_the_services_read_them() =>
        UpgradeAsync("0.5.2", "FeatureFlagOverrides");

    /// <summary>The upgrade from the last migration of a release; the name of that migration has no timestamp.</summary>
    protected async Task UpgradeAsync(string release, string lastMigration)
    {
        using var host = await DatabaseHost.CreateAsync(database, migrate: false, extend: Extend);
        string target;
        await using (var context = await host.ContextAsync())
        {
            target = context.Database.GetMigrations().Single(m => m.EndsWith("_" + lastMigration, StringComparison.Ordinal));
        }

        // The old schema, with rows in every table that it has.
        await MigrateAsync(host, target);
        var hasFlags = await TableExistsAsync(host, c => c.FeatureFlagOverrides);
        Assert.Equal(release != "0.3.0", hasFlags);

        // The old schema has no audit "via" column and no admin "token_stamp" column (later migrations
        // add them), so the audit writer, the CLI and the admin entity, which insert through the current
        // model, cannot write here: the admin and the audit entry go in through SQL for the old columns.
        var admin = Guid.CreateVersion7();
        await WriteOldAdminAsync(host, admin);
        await host.InUnitAsync(async (c, ct) =>
        {
            var superAdmin = await c.Roles.SingleAsync(r => r.NormalizedName == "SUPERADMIN", ct);
            c.RoleAssignments.Add(new AdminRoleAssignment { AdminId = admin, RoleId = superAdmin.Id, AssignedAt = Now, AssignedBy = "system:test" });
            return await c.SaveChangesAsync(ct);
        });
        var oldAuditId = await WriteOldAuditAsync(host);
        await host.InUnitAsync(async (c, ct) =>
        {
            var role = new AdminRole { Id = Guid.NewGuid(), Name = "Support", NormalizedName = "SUPPORT", Description = "Own role", Kind = AdminRoleKinds.Custom, CreatedAt = Now, UpdatedAt = Now, UpdatedBy = "system:test", Version = 3 };
            role.Permissions.Add(new AdminRolePermission { Permission = "users.view" });
            c.Roles.Add(role);
            c.RoleAssignments.Add(new AdminRoleAssignment { AdminId = admin, RoleId = role.Id, AssignedAt = Now, AssignedBy = "system:test" });
            c.Settings.Add(new AdminSetting { Key = "upgrade.k", Value = "{\"a\": 1}", UpdatedAt = Now, UpdatedBy = "system:test" });
            c.DataProtectionKeys.Add(new DataProtectionKey { FriendlyName = "key-1", Xml = "<key id=\"1\" />" });
            c.RecoveryCodes.Add(new AdminRecoveryCode { Id = Guid.NewGuid(), AdminId = admin, CodeHash = [1, 2, 3], CreatedAt = Now });
            c.Invitations.Add(new AdminInvitation { Id = Guid.NewGuid(), Email = "new@example.com", NormalizedEmail = "NEW@EXAMPLE.COM", RoleIds = [role.Id], TokenHash = [4, 5], CreatedAt = Now, ExpiresAt = Now.AddDays(7), CreatedBy = admin });
            c.Tokens.Add(new AdminToken { Id = Guid.NewGuid(), Purpose = AdminToken.PasswordResetPurpose, AdminId = admin, TokenHash = [6, 7], CreatedAt = Now, CreatedBy = "system:test", ExpiresAt = Now.AddHours(1) });
            c.CodeRoleSync.Add(new AdminCodeRoleSyncState { ProcessStartedAt = Now, RolesHash = "hash-old", SyncedAt = Now });
            if (hasFlags)
            {
                c.FeatureFlagOverrides.Add(new AdminFeatureFlagOverride { Key = "Checkout:NewFlow", Kind = "declared", ValueType = "bool", Value = "true", Reason = "Ticket 7", UpdatedAt = Now, UpdatedBy = "system:test", Version = 2 });
            }

            return await c.SaveChangesAsync(ct);
        });

        // The upgrade to the current migrations.
        await host.Get<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None);
        await using (var context = await host.ContextAsync())
        {
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
            Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        }

        // The rows, through the current model.
        await using (var context = await host.ContextAsync())
        {
            var account = await context.Admins.SingleAsync();
            Assert.Equal(("old@example.com", true, admin), (account.Email, account.IsActive, account.Id));
            // AdminTokenStamp adds the column with no backfill: the admin gets a value at its first token issue.
            Assert.Null(account.TokenStamp);
            Assert.Equal(["ADMIN", "MANAGER", "SUPERADMIN", "SUPPORT"], await context.Roles.OrderBy(r => r.NormalizedName).Select(r => r.NormalizedName).ToListAsync());
            var support = await context.Roles.Include(r => r.Permissions).SingleAsync(r => r.NormalizedName == "SUPPORT");
            Assert.Equal(("Own role", 3), (support.Description, support.Version));
            Assert.Equal(["users.view"], support.Permissions.Select(p => p.Permission));
            Assert.Equal(2, await context.RoleAssignments.CountAsync(a => a.AdminId == admin));
            Assert.Equal("{\"a\": 1}", (await context.Settings.SingleAsync(s => s.Key == "upgrade.k")).Value);
            Assert.Equal("<key id=\"1\" />", (await context.DataProtectionKeys.SingleAsync()).Xml);
            Assert.Equal([1, 2, 3], (await context.RecoveryCodes.SingleAsync(c => c.AdminId == admin)).CodeHash);
            Assert.Equal(["NEW@EXAMPLE.COM"], await context.Invitations.Select(i => i.NormalizedEmail).ToListAsync());
            Assert.Equal(AdminToken.PasswordResetPurpose, (await context.Tokens.SingleAsync(t => t.AdminId == admin)).Purpose);
            var sync = await context.CodeRoleSync.SingleAsync();
            Assert.Equal(("hash-old", Now), (sync.RolesHash, sync.SyncedAt));
        }

        // The audit entry, through the reader, and the guard still holds for it.
        await using (var scope = host.Host.Services.CreateAsyncScope())
        {
            var reader = scope.ServiceProvider.GetRequiredService<IAdminAuditReader>();
            var detail = await reader.GetAsync(oldAuditId);
            Assert.NotNull(detail);
            Assert.Equal(("tests.old", "t1", "Ticket 7", "old-correlation"), (detail.Entry.Action, detail.Entry.TargetId, detail.Reason, detail.CorrelationId));
            Assert.Null(detail.Entry.Via);
            var page = await reader.ListAsync(new AdminAuditPageRequest(new AdminAuditFilter(), 50));
            Assert.Contains(page.Items, i => i.Id == oldAuditId);
        }

        await using (var viaContext = await host.ContextAsync())
        {
            Assert.Null(await viaContext.AuditEntries.Where(e => e.Id == oldAuditId).Select(e => e.Via).SingleAsync());
        }

        var update = await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => host.InUnitAsync((c, ct) =>
            c.AuditEntries.Where(e => e.Id == oldAuditId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Reason, "changed"), ct)));
        Assert.Equal(AdminDbError.Guard, AdminDbErrors.Classify(update));
        var newAuditId = await host.InUnitAsync((_, ct) => host.Get<AdminAuditWriter>().WriteAsync(Actor, new AdminAuditEntry("tests.new", "test", null), null, "c", ct));
        Assert.True(newAuditId > oldAuditId);

        // The flag override, through the flag service (a 0.3.0 database has none).
        await using (var scope = host.Host.Services.CreateAsyncScope())
        {
            var list = await scope.ServiceProvider.GetRequiredService<FlagsService>().ListAsync(CancellationToken.None);
            var row = list.Rows.Single(r => r.Declaration.Key == "Checkout:NewFlow");
            Assert.Equal(hasFlags ? ("true", 2) : ("false", 0), (row.Value, row.Override?.Version ?? 0));
        }

        // The table that the old schema lacks works for the old admin.
        await host.InUnitAsync(async (c, ct) =>
        {
            c.DashboardPreferences.Add(new AdminDashboardPreference { AdminId = admin, WidgetId = "w.1", Hidden = true, Position = 0, UpdatedAt = Now });
            return await c.SaveChangesAsync(ct);
        });
        await using (var context = await host.ContextAsync())
        {
            Assert.Equal(["w.1"], await context.DashboardPreferences.Where(p => p.AdminId == admin).Select(p => p.WidgetId).ToListAsync());
        }
    }

    private static DateTimeOffset Now { get; } = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static void Extend(Microsoft.Extensions.Hosting.HostApplicationBuilder builder, AdminKitBuilder adminKit)
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Checkout:NewFlow"] = "false" });
        adminKit.AddFeatureFlags(builder.Configuration, flags => flags.AddFlag("Checkout:NewFlow"));
        builder.Services.AddScoped<IAdminAuthorization, AllowAll>();
    }

    // Constant SQL for each provider (the table name differs); the insert trigger sets the time.
    private static async Task<long> WriteOldAuditAsync(DatabaseHost host)
    {
        await using var context = await host.ContextAsync();
        var (insert, select) = context.Database.ProviderName switch
        {
            { } name when name.Contains("Sqlite", StringComparison.Ordinal) => (SqliteInsert, SqliteSelect),
            _ => (SchemaInsert, SchemaSelect),
        };
        await context.Database.ExecuteSqlRawAsync(insert);
        return await context.Database.SqlQueryRaw<long>(select).SingleAsync();
    }

    private static async Task WriteOldAdminAsync(DatabaseHost host, Guid admin)
    {
        await using var context = await host.ContextAsync();
        if (context.Database.ProviderName?.Contains("Sqlite", StringComparison.Ordinal) == true)
        {
            // SQLite keeps a Guid as upper-case text and a time as UTC microseconds since 1970.
            var id = admin.ToString().ToUpperInvariant();
            var now = (Now.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10;
            await context.Database.ExecuteSqlAsync($"INSERT INTO \"admin_admins\" (\"id\", \"email\", \"normalized_email\", \"display_name\", \"password_hash\", \"password_changed_at\", \"security_stamp\", \"mfa_enabled\", \"access_failed_count\", \"is_active\", \"created_at\", \"created_by\", \"version\") VALUES ({id}, 'old@example.com', 'OLD@EXAMPLE.COM', 'Old', 'hash', {now}, 'stamp', 0, 0, 1, {now}, 'system:test', 0)");
            return;
        }

        await context.Database.ExecuteSqlAsync($"INSERT INTO \"admin\".\"admins\" (\"id\", \"email\", \"normalized_email\", \"display_name\", \"password_hash\", \"password_changed_at\", \"security_stamp\", \"mfa_enabled\", \"access_failed_count\", \"is_active\", \"created_at\", \"created_by\", \"version\") VALUES ({admin}, 'old@example.com', 'OLD@EXAMPLE.COM', 'Old', 'hash', {Now}, 'stamp', {false}, 0, {true}, {Now}, 'system:test', 0)");
    }

    private const string Columns = "(\"actor_kind\", \"actor_id\", \"actor_name\", \"action\", \"module\", \"target_type\", \"target_id\", \"outcome\", \"reason\", \"correlation_id\") "
        + "VALUES ('system', 'test', 'test', 'tests.old', 'tests', 'test', 't1', 'succeeded', 'Ticket 7', 'old-correlation')";

    private const string SchemaInsert = "INSERT INTO \"admin\".\"audit_entries\" " + Columns;
    private const string SchemaSelect = "SELECT \"id\" AS \"Value\" FROM \"admin\".\"audit_entries\" WHERE \"action\" = 'tests.old'";
    private const string SqliteInsert = "INSERT INTO \"admin_audit_entries\" " + Columns;
    private const string SqliteSelect = "SELECT \"id\" AS \"Value\" FROM \"admin_audit_entries\" WHERE \"action\" = 'tests.old'";

    private static async Task MigrateAsync(DatabaseHost host, string target)
    {
        await using var context = await host.ContextAsync();
        await context.GetService<IMigrator>().MigrateAsync(target);
    }

    private static async Task<bool> TableExistsAsync<T>(DatabaseHost host, Func<AdminKitDbContext, DbSet<T>> set)
        where T : class
    {
        await using var context = await host.ContextAsync();
        try
        {
            _ = await set(context).AsNoTracking().CountAsync();
            return true;
        }
        catch (System.Data.Common.DbException)
        {
            return false;
        }
    }

    private sealed class AllowAll : IAdminAuthorization
    {
        public Task<bool> HasPermissionAsync(string permission, CancellationToken ct = default) => Task.FromResult(true);

        public Task EnsurePermissionAsync(string permission, CancellationToken ct = default) => Task.CompletedTask;
    }
}
