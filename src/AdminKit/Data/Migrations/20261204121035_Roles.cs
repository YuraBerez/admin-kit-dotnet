using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class Roles : Migration
{
    private static readonly string[] RoleColumns = ["id", "code_removed_at", "created_at", "description", "kind", "name", "normalized_name", "updated_at", "updated_by", "version"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "roles",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                normalized_name = table.Column<string>(type: "text", nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                kind = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<string>(type: "text", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                code_removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_roles", x => x.id);
                table.CheckConstraint("ck_roles_kind", "kind IN ('built_in', 'code', 'custom')");
            });

        migrationBuilder.CreateTable(
            name: "admin_roles",
            schema: "admin",
            columns: table => new
            {
                admin_id = table.Column<Guid>(type: "uuid", nullable: false),
                role_id = table.Column<Guid>(type: "uuid", nullable: false),
                assigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                assigned_by = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_roles", x => new { x.admin_id, x.role_id });
                table.ForeignKey(
                    name: "fk_admin_roles_admins_admin_id",
                    column: x => x.admin_id,
                    principalSchema: "admin",
                    principalTable: "admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_admin_roles_roles_role_id",
                    column: x => x.role_id,
                    principalSchema: "admin",
                    principalTable: "roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "role_permissions",
            schema: "admin",
            columns: table => new
            {
                role_id = table.Column<Guid>(type: "uuid", nullable: false),
                permission = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_role_permissions", x => new { x.role_id, x.permission });
                table.ForeignKey(
                    name: "fk_role_permissions_roles_role_id",
                    column: x => x.role_id,
                    principalSchema: "admin",
                    principalTable: "roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            schema: "admin",
            table: "roles",
            columns: RoleColumns,
            values: new object[] { new Guid("00000000-0000-0000-0000-000000000001"), null, new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Every permission.", "built_in", "SuperAdmin", "SUPERADMIN", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "system:migrate", 1 });

        migrationBuilder.InsertData(
            schema: "admin",
            table: "roles",
            columns: RoleColumns,
            values: new object[] { new Guid("00000000-0000-0000-0000-000000000002"), null, new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "The permissions that modules grant to Admin.", "built_in", "Admin", "ADMIN", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "system:migrate", 1 });

        migrationBuilder.InsertData(
            schema: "admin",
            table: "roles",
            columns: RoleColumns,
            values: new object[] { new Guid("00000000-0000-0000-0000-000000000003"), null, new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "The permissions that modules grant to Manager.", "built_in", "Manager", "MANAGER", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "system:migrate", 1 });

        // Before this migration every admin counted as SuperAdmin (#4). Keep that: every admin
        // without a role row gets the SuperAdmin role, else the only admin loses access.
        migrationBuilder.Sql("""
            INSERT INTO admin.admin_roles (admin_id, role_id, assigned_at, assigned_by)
            SELECT a.id, '00000000-0000-0000-0000-000000000001', now(), 'system:migrate'
            FROM admin.admins a
            WHERE NOT EXISTS (SELECT 1 FROM admin.admin_roles r WHERE r.admin_id = a.id);
            """);

        migrationBuilder.CreateIndex(
            name: "ix_admin_roles_role_id",
            schema: "admin",
            table: "admin_roles",
            column: "role_id");

        migrationBuilder.CreateIndex(
            name: "ix_roles_normalized_name",
            schema: "admin",
            table: "roles",
            column: "normalized_name",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_roles",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "role_permissions",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "roles",
            schema: "admin");
    }
}
