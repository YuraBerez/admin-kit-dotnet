using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class DashboardLayout : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "admin_dashboard_layout",
            columns: table => new
            {
                admin_id = table.Column<Guid>(type: "TEXT", nullable: false),
                widget_id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                hidden = table.Column<bool>(type: "INTEGER", nullable: false),
                position = table.Column<int>(type: "INTEGER", nullable: true),
                updated_at = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_dashboard_layout", x => new { x.admin_id, x.widget_id });
                table.ForeignKey(
                    name: "fk_admin_dashboard_layout_admin_admins_admin_id",
                    column: x => x.admin_id,
                    principalTable: "admin_admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_dashboard_layout");
    }
}
