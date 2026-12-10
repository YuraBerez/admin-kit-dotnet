using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class Admins : Migration
{
    private static readonly string[] RecoveryCodeIndexColumns = ["admin_id", "code_hash"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "admins",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                email = table.Column<string>(type: "text", nullable: false),
                normalized_email = table.Column<string>(type: "text", nullable: false),
                display_name = table.Column<string>(type: "text", nullable: false),
                password_hash = table.Column<string>(type: "text", nullable: false),
                password_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                security_stamp = table.Column<string>(type: "text", nullable: false),
                totp_secret = table.Column<byte[]>(type: "bytea", nullable: true),
                totp_pending_secret = table.Column<byte[]>(type: "bytea", nullable: true),
                totp_last_time_step = table.Column<long>(type: "bigint", nullable: true),
                mfa_enabled = table.Column<bool>(type: "boolean", nullable: false),
                pending_sign_in_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                pending_sign_in_step = table.Column<string>(type: "text", nullable: true),
                access_failed_count = table.Column<int>(type: "integer", nullable: false),
                lockout_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                is_active = table.Column<bool>(type: "boolean", nullable: false),
                deactivated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                last_sign_in_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admins", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "data_protection_keys",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                friendly_name = table.Column<string>(type: "text", nullable: true),
                xml = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_data_protection_keys", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "admin_invitations",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                email = table.Column<string>(type: "text", nullable: false),
                normalized_email = table.Column<string>(type: "text", nullable: false),
                role_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                accepted_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_by = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_invitations", x => x.id);
                table.ForeignKey(
                    name: "fk_admin_invitations_admins_created_by",
                    column: x => x.created_by,
                    principalSchema: "admin",
                    principalTable: "admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "admin_recovery_codes",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                admin_id = table.Column<Guid>(type: "uuid", nullable: false),
                code_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_recovery_codes", x => x.id);
                table.ForeignKey(
                    name: "fk_admin_recovery_codes_admins_admin_id",
                    column: x => x.admin_id,
                    principalSchema: "admin",
                    principalTable: "admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "admin_tokens",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                purpose = table.Column<string>(type: "text", nullable: false),
                admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_tokens", x => x.id);
                table.CheckConstraint("ck_admin_tokens_purpose", "purpose IN ('setup', 'password_reset')");
                table.ForeignKey(
                    name: "fk_admin_tokens_admins_admin_id",
                    column: x => x.admin_id,
                    principalSchema: "admin",
                    principalTable: "admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_admin_invitations_created_by",
            schema: "admin",
            table: "admin_invitations",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_admin_invitations_normalized_email",
            schema: "admin",
            table: "admin_invitations",
            column: "normalized_email",
            unique: true,
            filter: "accepted_at IS NULL AND revoked_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_admin_invitations_token_hash",
            schema: "admin",
            table: "admin_invitations",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_recovery_codes_admin_id_code_hash",
            schema: "admin",
            table: "admin_recovery_codes",
            columns: RecoveryCodeIndexColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_tokens_admin_id",
            schema: "admin",
            table: "admin_tokens",
            column: "admin_id");

        migrationBuilder.CreateIndex(
            name: "ix_admin_tokens_token_hash",
            schema: "admin",
            table: "admin_tokens",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admins_normalized_email",
            schema: "admin",
            table: "admins",
            column: "normalized_email",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_invitations",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "admin_recovery_codes",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "admin_tokens",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "data_protection_keys",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "admins",
            schema: "admin");
    }
}
