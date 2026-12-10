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

    // The guard of the append-only log (ADR-0012). The triggers apply to every user; only a user with
    // ALTER on the table (the owner, db_owner, db_ddladmin) can disable them, and the runtime user
    // has no such right (DENY UPDATE, no ALTER). Error 50001 marks a guard error; in a trigger
    // XACT_ABORT is on, so the transaction rolls back. The 90 days are a constant: only a new
    // migration changes the floor. TRUNCATE fires no trigger: it needs ALTER, and the empty guard
    // table with a foreign key to audit_entries stops it for every user.
    internal const string InsertGuardSql = """
        CREATE TRIGGER [admin].[audit_entries_insert] ON [admin].[audit_entries] AFTER INSERT AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted
                       WHERE occurred_at < DATEADD(second, -5, SYSUTCDATETIME()) OR occurred_at > DATEADD(second, 5, SYSUTCDATETIME()))
                THROW 50001, 'admin.audit_entries: occurred_at must be the database time', 1;
        END
        """;

    internal const string UpdateGuardSql = """
        CREATE TRIGGER [admin].[audit_entries_update] ON [admin].[audit_entries] INSTEAD OF UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted)
                THROW 50001, 'admin.audit_entries is append-only: UPDATE is not allowed', 1;
        END
        """;

    internal const string DeleteGuardSql = """
        CREATE TRIGGER [admin].[audit_entries_delete] ON [admin].[audit_entries] AFTER DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM deleted WHERE occurred_at > DATEADD(day, -90, SYSUTCDATETIME()))
                THROW 50001, 'admin.audit_entries: an entry newer than 90 days cannot be deleted', 1;
        END
        """;

    internal const string TruncateGuardSql = """
        CREATE TABLE [admin].[audit_truncate_guard] (
            [audit_id] bigint NOT NULL CONSTRAINT [fk_audit_truncate_guard_audit_entries] REFERENCES [admin].[audit_entries] ([id])
        );
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "admin");

        migrationBuilder.CreateTable(
            name: "admins",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                email = table.Column<string>(type: "nvarchar(max)", nullable: false),
                normalized_email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                display_name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                password_hash = table.Column<string>(type: "nvarchar(max)", nullable: false),
                password_changed_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                security_stamp = table.Column<string>(type: "nvarchar(max)", nullable: false),
                totp_secret = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                totp_pending_secret = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                totp_last_time_step = table.Column<long>(type: "bigint", nullable: true),
                mfa_enabled = table.Column<bool>(type: "bit", nullable: false),
                pending_sign_in_hash = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                pending_sign_in_step = table.Column<string>(type: "nvarchar(max)", nullable: true),
                access_failed_count = table.Column<int>(type: "int", nullable: false),
                lockout_end = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                is_active = table.Column<bool>(type: "bit", nullable: false),
                deactivated_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                created_by = table.Column<string>(type: "nvarchar(max)", nullable: false),
                last_sign_in_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                version = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admins", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "audit_entries",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                occurred_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                actor_kind = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false, collation: "Latin1_General_100_BIN2"),
                actor_id = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                actor_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ip = table.Column<byte[]>(type: "varbinary(16)", maxLength: 16, nullable: true),
                action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                module = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, collation: "Latin1_General_100_BIN2"),
                target_type = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                target_id = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2"),
                outcome = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false, collation: "Latin1_General_100_BIN2"),
                attempt_id = table.Column<long>(type: "bigint", nullable: true),
                before = table.Column<string>(type: "nvarchar(max)", nullable: true),
                after = table.Column<string>(type: "nvarchar(max)", nullable: true),
                reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                correlation_id = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_entries", x => x.id);
                table.CheckConstraint("ck_audit_entries_action", "action COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^a-z0-9_.]%' AND action COLLATE Latin1_General_100_BIN2 LIKE '[a-z]%.[a-z]%' AND action NOT LIKE '%.' AND action NOT LIKE '%..%'");
                table.CheckConstraint("ck_audit_entries_actor_kind", "actor_kind IN ('admin', 'system', 'anonymous')");
                table.CheckConstraint("ck_audit_entries_after_json", "after IS NULL OR ISJSON(after) = 1");
                table.CheckConstraint("ck_audit_entries_before_json", "before IS NULL OR ISJSON(before) = 1");
                table.CheckConstraint("ck_audit_entries_outcome", "outcome IN ('succeeded', 'failed', 'attempted')");
            });

        migrationBuilder.CreateTable(
            name: "code_role_sync",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<int>(type: "int", nullable: false),
                process_started_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                roles_hash = table.Column<string>(type: "nvarchar(max)", nullable: false),
                synced_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_code_role_sync", x => x.id);
                table.CheckConstraint("ck_code_role_sync_single_row", "id = 1");
            });

        migrationBuilder.CreateTable(
            name: "data_protection_keys",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                friendly_name = table.Column<string>(type: "nvarchar(max)", nullable: true),
                xml = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_data_protection_keys", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "roles",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                normalized_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, collation: "Latin1_General_100_BIN2"),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                updated_by = table.Column<string>(type: "nvarchar(max)", nullable: false),
                version = table.Column<int>(type: "int", nullable: false),
                code_removed_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_roles", x => x.id);
                table.CheckConstraint("ck_roles_kind", "kind IN ('built_in', 'code', 'custom')");
            });

        migrationBuilder.CreateTable(
            name: "settings",
            schema: "admin",
            columns: table => new
            {
                key = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                value = table.Column<string>(type: "nvarchar(max)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                updated_by = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_settings", x => x.key);
                table.CheckConstraint("ck_settings_value_json", "ISJSON(value) = 1");
            });

        migrationBuilder.CreateTable(
            name: "admin_invitations",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                email = table.Column<string>(type: "nvarchar(max)", nullable: false),
                normalized_email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                role_ids = table.Column<string>(type: "nvarchar(max)", nullable: false),
                token_hash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                created_by = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                accepted_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                accepted_admin_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                revoked_by = table.Column<string>(type: "nvarchar(max)", nullable: true)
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
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                admin_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                code_hash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true)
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
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                purpose = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, collation: "Latin1_General_100_BIN2"),
                admin_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                token_hash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                created_by = table.Column<string>(type: "nvarchar(max)", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true)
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

        migrationBuilder.CreateTable(
            name: "admin_roles",
            schema: "admin",
            columns: table => new
            {
                admin_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                role_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                assigned_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                assigned_by = table.Column<string>(type: "nvarchar(max)", nullable: false)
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
                role_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                permission = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2")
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
            columns: AdminIdCodeHashColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_roles_role_id",
            schema: "admin",
            table: "admin_roles",
            column: "role_id");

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

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_actor_id_id",
            schema: "admin",
            table: "audit_entries",
            columns: ActorIdIdColumns);

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_attempt_id",
            schema: "admin",
            table: "audit_entries",
            column: "attempt_id",
            filter: "attempt_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_correlation_id",
            schema: "admin",
            table: "audit_entries",
            column: "correlation_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_module_action_id",
            schema: "admin",
            table: "audit_entries",
            columns: ModuleActionIdColumns);

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_occurred_at_id",
            schema: "admin",
            table: "audit_entries",
            columns: OccurredAtIdColumns);

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_target_type_target_id_id",
            schema: "admin",
            table: "audit_entries",
            columns: TargetTypeTargetIdIdColumns);

        migrationBuilder.CreateIndex(
            name: "ix_roles_normalized_name",
            schema: "admin",
            table: "roles",
            column: "normalized_name",
            unique: true);

        migrationBuilder.Sql(InsertGuardSql);
        migrationBuilder.Sql(UpdateGuardSql);
        migrationBuilder.Sql(DeleteGuardSql);
        migrationBuilder.Sql(TruncateGuardSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE [admin].[audit_truncate_guard];");
        migrationBuilder.Sql("DROP TRIGGER [admin].[audit_entries_delete];");
        migrationBuilder.Sql("DROP TRIGGER [admin].[audit_entries_update];");
        migrationBuilder.Sql("DROP TRIGGER [admin].[audit_entries_insert];");

        migrationBuilder.DropTable(
            name: "admin_invitations",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "admin_recovery_codes",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "admin_roles",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "admin_tokens",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "audit_entries",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "code_role_sync",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "data_protection_keys",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "role_permissions",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "settings",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "admins",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "roles",
            schema: "admin");
    }
}
