using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class InitialCreate : Migration
{
    private static readonly string[] ActorIdIdColumns = ["actor_id", "id"];
    private static readonly string[] AdminIdCodeHashColumns = ["admin_id", "code_hash"];
    private static readonly string[] RoleColumns = ["id", "code_removed_at", "created_at", "description", "kind", "name", "normalized_name", "updated_at", "updated_by", "version"];
    private static readonly string[] ModuleActionIdColumns = ["module", "action", "id"];
    private static readonly string[] OccurredAtIdColumns = ["occurred_at", "id"];
    private static readonly string[] TargetTypeTargetIdIdColumns = ["target_type", "target_id", "id"];

    // The guard of the append-only log (ADR-0012). SQLite has no roles: every process that can write
    // the database file can drop these triggers. They stop bugs and the UI, not an attacker. RAISE
    // (ABORT) gives SQLITE_CONSTRAINT_TRIGGER, which AdminKit reads as a guard error. The 90 days are
    // a constant: only a new migration changes the floor.
    internal const string UpdateGuardSql = """
        CREATE TRIGGER admin_audit_entries_update BEFORE UPDATE ON admin_audit_entries
        BEGIN
            SELECT RAISE(ABORT, 'admin_audit_entries is append-only: UPDATE is not allowed');
        END;
        """;

    internal const string DeleteGuardSql = """
        CREATE TRIGGER admin_audit_entries_delete BEFORE DELETE ON admin_audit_entries
        WHEN OLD.occurred_at > CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER) - 90 * 86400000000
        BEGIN
            SELECT RAISE(ABORT, 'admin_audit_entries: an entry newer than 90 days cannot be deleted');
        END;
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "admin_admins",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                email = table.Column<string>(type: "TEXT", nullable: false),
                normalized_email = table.Column<string>(type: "TEXT", nullable: false),
                display_name = table.Column<string>(type: "TEXT", nullable: false),
                password_hash = table.Column<string>(type: "TEXT", nullable: false),
                password_changed_at = table.Column<long>(type: "INTEGER", nullable: false),
                security_stamp = table.Column<string>(type: "TEXT", nullable: false),
                totp_secret = table.Column<byte[]>(type: "BLOB", nullable: true),
                totp_pending_secret = table.Column<byte[]>(type: "BLOB", nullable: true),
                totp_last_time_step = table.Column<long>(type: "INTEGER", nullable: true),
                mfa_enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                pending_sign_in_hash = table.Column<byte[]>(type: "BLOB", nullable: true),
                pending_sign_in_step = table.Column<string>(type: "TEXT", nullable: true),
                access_failed_count = table.Column<int>(type: "INTEGER", nullable: false),
                lockout_end = table.Column<long>(type: "INTEGER", nullable: true),
                is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                deactivated_at = table.Column<long>(type: "INTEGER", nullable: true),
                created_at = table.Column<long>(type: "INTEGER", nullable: false),
                created_by = table.Column<string>(type: "TEXT", nullable: false),
                last_sign_in_at = table.Column<long>(type: "INTEGER", nullable: true),
                version = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_admins", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "admin_audit_entries",
            columns: table => new
            {
                id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                occurred_at = table.Column<long>(type: "INTEGER", nullable: false, defaultValueSql: "CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)"),
                actor_kind = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                actor_id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                actor_name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                ip = table.Column<byte[]>(type: "BLOB", nullable: true),
                action = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                module = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                target_type = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                target_id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                outcome = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                attempt_id = table.Column<long>(type: "INTEGER", nullable: true),
                before = table.Column<string>(type: "TEXT", nullable: true),
                after = table.Column<string>(type: "TEXT", nullable: true),
                reason = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                correlation_id = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_audit_entries", x => x.id);
                table.CheckConstraint("ck_audit_entries_action", "action GLOB '[a-z]*.[a-z]*' AND action NOT GLOB '*[^a-z0-9_.]*' AND action NOT GLOB '*.' AND action NOT GLOB '*..*'");
                table.CheckConstraint("ck_audit_entries_actor_kind", "actor_kind IN ('admin', 'system', 'anonymous')");
                table.CheckConstraint("ck_audit_entries_after_json", "after IS NULL OR json_valid(after)");
                table.CheckConstraint("ck_audit_entries_before_json", "before IS NULL OR json_valid(before)");
                table.CheckConstraint("ck_audit_entries_outcome", "outcome IN ('succeeded', 'failed', 'attempted')");
            });

        migrationBuilder.CreateTable(
            name: "admin_code_role_sync",
            columns: table => new
            {
                id = table.Column<int>(type: "INTEGER", nullable: false),
                process_started_at = table.Column<long>(type: "INTEGER", nullable: false),
                roles_hash = table.Column<string>(type: "TEXT", nullable: false),
                synced_at = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_code_role_sync", x => x.id);
                table.CheckConstraint("ck_code_role_sync_single_row", "id = 1");
            });

        migrationBuilder.CreateTable(
            name: "admin_data_protection_keys",
            columns: table => new
            {
                id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                friendly_name = table.Column<string>(type: "TEXT", nullable: true),
                xml = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_data_protection_keys", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "admin_roles",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                name = table.Column<string>(type: "TEXT", nullable: false),
                normalized_name = table.Column<string>(type: "TEXT", nullable: false),
                description = table.Column<string>(type: "TEXT", nullable: true),
                kind = table.Column<string>(type: "TEXT", nullable: false),
                created_at = table.Column<long>(type: "INTEGER", nullable: false),
                updated_at = table.Column<long>(type: "INTEGER", nullable: false),
                updated_by = table.Column<string>(type: "TEXT", nullable: false),
                version = table.Column<int>(type: "INTEGER", nullable: false),
                code_removed_at = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_roles", x => x.id);
                table.CheckConstraint("ck_roles_kind", "kind IN ('built_in', 'code', 'custom')");
            });

        migrationBuilder.CreateTable(
            name: "admin_settings",
            columns: table => new
            {
                key = table.Column<string>(type: "TEXT", nullable: false),
                value = table.Column<string>(type: "TEXT", nullable: false),
                updated_at = table.Column<long>(type: "INTEGER", nullable: false),
                updated_by = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_settings", x => x.key);
                table.CheckConstraint("ck_settings_value_json", "json_valid(value)");
            });

        migrationBuilder.CreateTable(
            name: "admin_admin_invitations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                email = table.Column<string>(type: "TEXT", nullable: false),
                normalized_email = table.Column<string>(type: "TEXT", nullable: false),
                role_ids = table.Column<string>(type: "TEXT", nullable: false),
                token_hash = table.Column<byte[]>(type: "BLOB", nullable: false),
                created_at = table.Column<long>(type: "INTEGER", nullable: false),
                expires_at = table.Column<long>(type: "INTEGER", nullable: false),
                created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                accepted_at = table.Column<long>(type: "INTEGER", nullable: true),
                accepted_admin_id = table.Column<Guid>(type: "TEXT", nullable: true),
                revoked_at = table.Column<long>(type: "INTEGER", nullable: true),
                revoked_by = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_admin_invitations", x => x.id);
                table.ForeignKey(
                    name: "fk_admin_admin_invitations_admin_admins_created_by",
                    column: x => x.created_by,
                    principalTable: "admin_admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "admin_admin_recovery_codes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                admin_id = table.Column<Guid>(type: "TEXT", nullable: false),
                code_hash = table.Column<byte[]>(type: "BLOB", nullable: false),
                created_at = table.Column<long>(type: "INTEGER", nullable: false),
                used_at = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_admin_recovery_codes", x => x.id);
                table.ForeignKey(
                    name: "fk_admin_admin_recovery_codes_admin_admins_admin_id",
                    column: x => x.admin_id,
                    principalTable: "admin_admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "admin_admin_tokens",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                purpose = table.Column<string>(type: "TEXT", nullable: false),
                admin_id = table.Column<Guid>(type: "TEXT", nullable: true),
                token_hash = table.Column<byte[]>(type: "BLOB", nullable: false),
                created_at = table.Column<long>(type: "INTEGER", nullable: false),
                created_by = table.Column<string>(type: "TEXT", nullable: false),
                expires_at = table.Column<long>(type: "INTEGER", nullable: false),
                used_at = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_admin_tokens", x => x.id);
                table.CheckConstraint("ck_admin_tokens_purpose", "purpose IN ('setup', 'password_reset')");
                table.ForeignKey(
                    name: "fk_admin_admin_tokens_admin_admins_admin_id",
                    column: x => x.admin_id,
                    principalTable: "admin_admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "admin_admin_roles",
            columns: table => new
            {
                admin_id = table.Column<Guid>(type: "TEXT", nullable: false),
                role_id = table.Column<Guid>(type: "TEXT", nullable: false),
                assigned_at = table.Column<long>(type: "INTEGER", nullable: false),
                assigned_by = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_admin_roles", x => new { x.admin_id, x.role_id });
                table.ForeignKey(
                    name: "fk_admin_admin_roles_admin_admins_admin_id",
                    column: x => x.admin_id,
                    principalTable: "admin_admins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_admin_admin_roles_admin_roles_role_id",
                    column: x => x.role_id,
                    principalTable: "admin_roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "admin_role_permissions",
            columns: table => new
            {
                role_id = table.Column<Guid>(type: "TEXT", nullable: false),
                permission = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_role_permissions", x => new { x.role_id, x.permission });
                table.ForeignKey(
                    name: "fk_admin_role_permissions_admin_roles_role_id",
                    column: x => x.role_id,
                    principalTable: "admin_roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "admin_roles",
            columns: RoleColumns,
            values: new object[] { new Guid("00000000-0000-0000-0000-000000000001"), null, 1767225600000000L, "Every permission.", "built_in", "SuperAdmin", "SUPERADMIN", 1767225600000000L, "system:migrate", 1 });



        migrationBuilder.InsertData(
            table: "admin_roles",
            columns: RoleColumns,
            values: new object[] { new Guid("00000000-0000-0000-0000-000000000002"), null, 1767225600000000L, "The permissions that modules grant to Admin.", "built_in", "Admin", "ADMIN", 1767225600000000L, "system:migrate", 1 });



        migrationBuilder.InsertData(
            table: "admin_roles",
            columns: RoleColumns,
            values: new object[] { new Guid("00000000-0000-0000-0000-000000000003"), null, 1767225600000000L, "The permissions that modules grant to Manager.", "built_in", "Manager", "MANAGER", 1767225600000000L, "system:migrate", 1 });

        migrationBuilder.CreateIndex(
            name: "ix_admin_admin_invitations_created_by",
            table: "admin_admin_invitations",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_admin_admin_invitations_normalized_email",
            table: "admin_admin_invitations",
            column: "normalized_email",
            unique: true,
            filter: "accepted_at IS NULL AND revoked_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_admin_admin_invitations_token_hash",
            table: "admin_admin_invitations",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_admin_recovery_codes_admin_id_code_hash",
            table: "admin_admin_recovery_codes",
            columns: AdminIdCodeHashColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_admin_roles_role_id",
            table: "admin_admin_roles",
            column: "role_id");

        migrationBuilder.CreateIndex(
            name: "ix_admin_admin_tokens_admin_id",
            table: "admin_admin_tokens",
            column: "admin_id");

        migrationBuilder.CreateIndex(
            name: "ix_admin_admin_tokens_token_hash",
            table: "admin_admin_tokens",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_admins_normalized_email",
            table: "admin_admins",
            column: "normalized_email",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_entries_actor_id_id",
            table: "admin_audit_entries",
            columns: ActorIdIdColumns);

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_entries_attempt_id",
            table: "admin_audit_entries",
            column: "attempt_id",
            filter: "attempt_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_entries_correlation_id",
            table: "admin_audit_entries",
            column: "correlation_id");

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_entries_module_action_id",
            table: "admin_audit_entries",
            columns: ModuleActionIdColumns);

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_entries_occurred_at_id",
            table: "admin_audit_entries",
            columns: OccurredAtIdColumns);

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_entries_target_type_target_id_id",
            table: "admin_audit_entries",
            columns: TargetTypeTargetIdIdColumns);

        migrationBuilder.CreateIndex(
            name: "ix_admin_roles_normalized_name",
            table: "admin_roles",
            column: "normalized_name",
            unique: true);

        migrationBuilder.Sql(UpdateGuardSql);
        migrationBuilder.Sql(DeleteGuardSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER admin_audit_entries_delete;");
        migrationBuilder.Sql("DROP TRIGGER admin_audit_entries_update;");

        migrationBuilder.DropTable(
            name: "admin_admin_invitations");

        migrationBuilder.DropTable(
            name: "admin_admin_recovery_codes");

        migrationBuilder.DropTable(
            name: "admin_admin_roles");

        migrationBuilder.DropTable(
            name: "admin_admin_tokens");

        migrationBuilder.DropTable(
            name: "admin_audit_entries");

        migrationBuilder.DropTable(
            name: "admin_code_role_sync");

        migrationBuilder.DropTable(
            name: "admin_data_protection_keys");

        migrationBuilder.DropTable(
            name: "admin_role_permissions");

        migrationBuilder.DropTable(
            name: "admin_settings");

        migrationBuilder.DropTable(
            name: "admin_admins");

        migrationBuilder.DropTable(
            name: "admin_roles");
    }
}
