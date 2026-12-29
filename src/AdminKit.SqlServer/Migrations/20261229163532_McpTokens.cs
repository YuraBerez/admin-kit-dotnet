using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class McpTokens : Migration
{
    private static readonly string[] AdminIdExpiresAtColumns = ["admin_id", "expires_at"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "mcp_tokens",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                admin_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                token_hash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                prefix = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                security_stamp = table.Column<string>(type: "nvarchar(max)", nullable: false),
                read_only = table.Column<bool>(type: "bit", nullable: false),
                mfa_until = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                last_used_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                last_used_ip = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                revoked_by = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_mcp_tokens", x => x.id);
                table.ForeignKey(
                    name: "fk_mcp_tokens_admins_admin_id",
                    column: x => x.admin_id,
                    principalSchema: "admin",
                    principalTable: "admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_mcp_tokens_admin_id_expires_at",
            schema: "admin",
            table: "mcp_tokens",
            columns: AdminIdExpiresAtColumns);

        migrationBuilder.CreateIndex(
            name: "ix_mcp_tokens_token_hash",
            schema: "admin",
            table: "mcp_tokens",
            column: "token_hash",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "mcp_tokens",
            schema: "admin");
    }
}
