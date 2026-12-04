using System;
using System.Net;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class Audit : Migration
{
    // The guard of the append-only log. It applies to every role, the owner too; only the owner
    // or a superuser can disable it. The 90 days are a constant: only a new migration changes the
    // floor. ERRCODE 42501 (insufficient_privilege) marks a guard error. The insert branch sets the
    // time and the ID: GENERATED ALWAYS still accepts an ID with OVERRIDING SYSTEM VALUE, and a
    // forged ID would break the log order and, as a future ID, block later inserts. A normal insert
    // so takes two sequence values; the gap is harmless (identity values have gaps anyway).
    internal const string GuardSql = """
        CREATE FUNCTION admin.audit_entries_guard() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $$
        BEGIN
          IF TG_OP = 'INSERT' THEN
            NEW.id := nextval(pg_get_serial_sequence('admin.audit_entries', 'id'));
            NEW.occurred_at := now();
            RETURN NEW;
          ELSIF TG_OP = 'UPDATE' THEN
            RAISE EXCEPTION 'admin.audit_entries is append-only: UPDATE is not allowed'
              USING ERRCODE = '42501';
          ELSIF TG_OP = 'DELETE' THEN
            IF OLD.occurred_at > now() - interval '90 days' THEN
              RAISE EXCEPTION 'admin.audit_entries: an entry newer than 90 days cannot be deleted'
                USING ERRCODE = '42501';
            END IF;
            RETURN OLD;
          ELSE
            RAISE EXCEPTION 'admin.audit_entries is append-only: TRUNCATE is not allowed'
              USING ERRCODE = '42501';
          END IF;
        END $$;

        CREATE TRIGGER audit_entries_insert BEFORE INSERT ON admin.audit_entries
          FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
        CREATE TRIGGER audit_entries_update BEFORE UPDATE ON admin.audit_entries
          FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
        CREATE TRIGGER audit_entries_delete BEFORE DELETE ON admin.audit_entries
          FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
        CREATE TRIGGER audit_entries_truncate BEFORE TRUNCATE ON admin.audit_entries
          FOR EACH STATEMENT EXECUTE FUNCTION admin.audit_entries_guard();
        """;

    private static readonly string[] ActorIndexColumns = ["actor_id", "id"];
    private static readonly string[] ModuleIndexColumns = ["module", "action", "id"];
    private static readonly string[] TimeIndexColumns = ["occurred_at", "id"];
    private static readonly string[] TargetIndexColumns = ["target_type", "target_id", "id"];

    internal const string DropGuardSql = """
        DROP TRIGGER audit_entries_truncate ON admin.audit_entries;
        DROP TRIGGER audit_entries_delete ON admin.audit_entries;
        DROP TRIGGER audit_entries_update ON admin.audit_entries;
        DROP TRIGGER audit_entries_insert ON admin.audit_entries;
        DROP FUNCTION admin.audit_entries_guard();
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "audit_entries",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                actor_kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                actor_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                actor_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                ip = table.Column<IPAddress>(type: "inet", nullable: true),
                action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                module = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                target_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                target_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                outcome = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                attempt_id = table.Column<long>(type: "bigint", nullable: true),
                before = table.Column<string>(type: "jsonb", nullable: true),
                after = table.Column<string>(type: "jsonb", nullable: true),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_entries", x => x.id);
                table.CheckConstraint("ck_audit_entries_action", "action ~ '^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*){1,3}$'");
                table.CheckConstraint("ck_audit_entries_actor_kind", "actor_kind IN ('admin', 'system', 'anonymous')");
                table.CheckConstraint("ck_audit_entries_outcome", "outcome IN ('succeeded', 'failed', 'attempted')");
            });

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_actor_id_id",
            schema: "admin",
            table: "audit_entries",
            columns: ActorIndexColumns);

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
            columns: ModuleIndexColumns);

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_occurred_at_id",
            schema: "admin",
            table: "audit_entries",
            columns: TimeIndexColumns);

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_target_type_target_id_id",
            schema: "admin",
            table: "audit_entries",
            columns: TargetIndexColumns);

        migrationBuilder.Sql(GuardSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(DropGuardSql);

        migrationBuilder.DropTable(
            name: "audit_entries",
            schema: "admin");
    }
}
