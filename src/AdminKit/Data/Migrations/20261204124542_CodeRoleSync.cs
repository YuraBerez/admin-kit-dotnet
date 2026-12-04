using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class CodeRoleSync : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "code_role_sync",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                process_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                roles_hash = table.Column<string>(type: "text", nullable: false),
                synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_code_role_sync", x => x.id);
                table.CheckConstraint("ck_code_role_sync_single_row", "id = 1");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "code_role_sync",
            schema: "admin");
    }
}
