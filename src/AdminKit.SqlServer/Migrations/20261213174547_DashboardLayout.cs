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
            name: "dashboard_layout",
            schema: "admin",
            columns: table => new
            {
                admin_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                widget_id = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                hidden = table.Column<bool>(type: "bit", nullable: false),
                position = table.Column<int>(type: "int", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_dashboard_layout", x => new { x.admin_id, x.widget_id });
                table.ForeignKey(
                    name: "fk_dashboard_layout_admins_admin_id",
                    column: x => x.admin_id,
                    principalSchema: "admin",
                    principalTable: "admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "dashboard_layout",
            schema: "admin");
    }
}
