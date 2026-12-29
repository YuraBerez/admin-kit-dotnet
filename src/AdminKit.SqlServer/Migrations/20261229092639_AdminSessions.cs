using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class AdminSessions : Migration
{
    private static readonly string[] AdminIdExpiresAtColumns = ["admin_id", "expires_at"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "admin_sessions",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                admin_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                security_stamp = table.Column<string>(type: "nvarchar(max)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                last_seen_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                device = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ip_summary = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                revoked_by = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_sessions", x => x.id);
                table.ForeignKey(
                    name: "fk_admin_sessions_admins_admin_id",
                    column: x => x.admin_id,
                    principalSchema: "admin",
                    principalTable: "admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_admin_sessions_admin_id_expires_at",
            schema: "admin",
            table: "admin_sessions",
            columns: AdminIdExpiresAtColumns);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_sessions",
            schema: "admin");
    }
}
