using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AdminKit.IntegrationTests.Authorization;

public sealed class RolesMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_role_tables_have_the_planned_columns_and_the_three_built_in_rows()
    {
        var db = await MigratedDatabaseAsync();

        Assert.Equal(
            "code_removed_at:timestamp with time zone,created_at:timestamp with time zone,description:text,id:uuid,kind:text,name:text,normalized_name:text,updated_at:timestamp with time zone,updated_by:text,version:integer",
            await ColumnsAsync(db, "roles"));
        Assert.Equal("permission:text,role_id:uuid", await ColumnsAsync(db, "role_permissions"));
        Assert.Equal("admin_id:uuid,assigned_at:timestamp with time zone,assigned_by:text,role_id:uuid", await ColumnsAsync(db, "admin_roles"));
        Assert.Equal(
            "00000000-0000-0000-0000-000000000001:SuperAdmin:built_in,00000000-0000-0000-0000-000000000002:Admin:built_in,00000000-0000-0000-0000-000000000003:Manager:built_in",
            await Sql.ScalarAsync(db, "SELECT string_agg(id || ':' || name || ':' || kind, ',' ORDER BY id) FROM admin.roles"));
        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.role_permissions"));
    }

    [Fact]
    public async Task The_kind_is_checked_and_the_normalized_name_is_unique()
    {
        var db = await MigratedDatabaseAsync();

        var kind = await Assert.ThrowsAsync<PostgresException>(() => Insert(db, "Other", "bad"));
        var name = await Assert.ThrowsAsync<PostgresException>(() => Insert(db, "superadmin", "custom"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, kind.SqlState);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, name.SqlState);
    }

    [Fact]
    public async Task A_role_delete_removes_its_permissions_and_is_refused_while_it_is_assigned()
    {
        var db = await MigratedDatabaseAsync();
        var roleId = await RoleRows.CreateCustomAsync(db, "module.read");
        await RoleRows.AssignAsync(db, Guid.NewGuid(), roleId);

        var assigned = await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecAsync(db, "DELETE FROM admin.roles WHERE id = @p0", roleId));
        await Sql.ExecAsync(db, "DELETE FROM admin.admin_roles WHERE role_id = @p0", roleId);
        await Sql.ExecAsync(db, "DELETE FROM admin.roles WHERE id = @p0", roleId);

        Assert.Equal(PostgresErrorCodes.RestrictViolation, assigned.SqlState);
        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.role_permissions"));
    }

    [Fact]
    public async Task An_admin_delete_removes_its_role_assignments_and_an_unknown_admin_cannot_get_a_role()
    {
        var db = await MigratedDatabaseAsync();
        var adminId = Guid.NewGuid();
        await RoleRows.AssignAsync(db, adminId, AdminKit.Authorization.AdminBuiltInRoleIds.Manager);

        await Sql.ExecAsync(db, "DELETE FROM admin.admins WHERE id = @p0", adminId);
        var unknown = await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecAsync(db,
            "INSERT INTO admin.admin_roles (admin_id, role_id, assigned_at, assigned_by) VALUES (@p0, @p1, now(), 'system:test')",
            Guid.NewGuid(), AdminKit.Authorization.AdminBuiltInRoleIds.Manager));

        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.admin_roles"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, unknown.SqlState);
    }

    [Fact]
    public async Task Admins_that_exist_before_the_roles_migration_become_SuperAdmin()
    {
        // The schema before #5: migrations up to Admins, with admins that have no role.
        var db = await postgres.CreateDatabaseAsync();
        await using (var context = Context(db))
        {
            await context.GetService<IMigrator>().MigrateAsync("20261204110842_Admins");
        }

        Assert.False(await Sql.TableExistsAsync(db, "admin.admin_roles"));
        var active = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        await RoleRows.CreateAdminAsync(db, active);
        await RoleRows.CreateAdminAsync(db, inactive, active: false);

        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);

        Assert.Equal(
            $"{AdminBuiltInRoleIds.SuperAdmin}:system:migrate",
            await Sql.ScalarAsync(db, $"SELECT string_agg(DISTINCT role_id || ':' || assigned_by, ',') FROM admin.admin_roles WHERE admin_id IN ('{active}', '{inactive}')"));
        Assert.Equal(2L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.admin_roles"));

        using var host = AdminKitHosts.Build(o => o.UseNpgsql(db));
        var evaluator = host.Services.GetRequiredService<AdminPermissionEvaluator>();
        var permissions = await evaluator.GetPermissionsAsync(active, CancellationToken.None);
        Assert.Contains(AdminKitPermissions.RolesManage, permissions);
        Assert.Contains(AdminKitPermissions.AdminsManage, permissions);

        // An active SuperAdmin exists, so the setup token stays refused.
        var setup = await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "setup-token");
        Assert.Equal(1, setup.ExitCode);
        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.admin_tokens"));
    }

    [Fact]
    public async Task The_model_has_no_change_without_a_migration()
    {
        var db = await MigratedDatabaseAsync();
        await using var context = Context(db);

        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    private static AdminKitDbContext Context(string db) => new(AdminKitDbContextOptions.Create(
        b => b.UseNpgsql(db, AdminKitDbContextOptions.ConfigureNpgsql), loggerFactory: null));

    private static Task Insert(string db, string name, string kind) => Sql.ExecAsync(db, """
        INSERT INTO admin.roles (id, name, normalized_name, kind, created_at, updated_at, updated_by, version)
        VALUES (gen_random_uuid(), @p0, upper(@p0), @p1, now(), now(), 'system:test', 1)
        """, name, kind);

    private static async Task<string> ColumnsAsync(string db, string table)
    {
        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT string_agg(column_name || ':' || data_type, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = 'admin' AND table_name = @t",
            connection);
        command.Parameters.AddWithValue("t", table);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
