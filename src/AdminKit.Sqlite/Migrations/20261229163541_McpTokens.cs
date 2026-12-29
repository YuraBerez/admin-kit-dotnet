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
            name: "admin_mcp_tokens",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                admin_id = table.Column<Guid>(type: "TEXT", nullable: false),
                name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                token_hash = table.Column<byte[]>(type: "BLOB", nullable: false),
                prefix = table.Column<string>(type: "TEXT", maxLength: 12, nullable: false),
                security_stamp = table.Column<string>(type: "TEXT", nullable: false),
                read_only = table.Column<bool>(type: "INTEGER", nullable: false),
                mfa_until = table.Column<long>(type: "INTEGER", nullable: true),
                created_at = table.Column<long>(type: "INTEGER", nullable: false),
                expires_at = table.Column<long>(type: "INTEGER", nullable: false),
                last_used_at = table.Column<long>(type: "INTEGER", nullable: true),
                last_used_ip = table.Column<string>(type: "TEXT", maxLength: 45, nullable: true),
                revoked_at = table.Column<long>(type: "INTEGER", nullable: true),
                revoked_by = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_mcp_tokens", x => x.id);
                table.ForeignKey(
                    name: "fk_admin_mcp_tokens_admin_admins_admin_id",
                    column: x => x.admin_id,
                    principalTable: "admin_admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_admin_mcp_tokens_admin_id_expires_at",
            table: "admin_mcp_tokens",
            columns: AdminIdExpiresAtColumns);

        migrationBuilder.CreateIndex(
            name: "ix_admin_mcp_tokens_token_hash",
            table: "admin_mcp_tokens",
            column: "token_hash",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_mcp_tokens");
    }
}
