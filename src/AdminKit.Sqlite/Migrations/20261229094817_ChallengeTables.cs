using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class ChallengeTables : Migration
{
    private static readonly string[] ProgramIdPositionColumns = ["program_id", "position"];
    private static readonly string[] ProgramIdVersionColumns = ["program_id", "version"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "admin_challenge_programs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                key = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                default_locale = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                state = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                published_version = table.Column<int>(type: "INTEGER", nullable: true),
                last_version = table.Column<int>(type: "INTEGER", nullable: false),
                created_at = table.Column<long>(type: "INTEGER", nullable: false),
                updated_at = table.Column<long>(type: "INTEGER", nullable: false),
                updated_by = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                version = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_challenge_programs", x => x.id);
                table.CheckConstraint("ck_challenge_programs_published_version", "(state = 'draft' AND published_version IS NULL) OR (state = 'published' AND published_version IS NOT NULL)");
                table.CheckConstraint("ck_challenge_programs_state", "state IN ('draft', 'published')");
            });

        migrationBuilder.CreateTable(
            name: "admin_challenge_days",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                program_id = table.Column<Guid>(type: "TEXT", nullable: false),
                position = table.Column<int>(type: "INTEGER", nullable: false),
                art_key = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                payload = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_challenge_days", x => x.id);
                table.CheckConstraint("ck_challenge_days_payload_json", "json_valid(payload)");
                table.ForeignKey(
                    name: "fk_admin_challenge_days_admin_challenge_programs_program_id",
                    column: x => x.program_id,
                    principalTable: "admin_challenge_programs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "admin_challenge_snapshots",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                program_id = table.Column<Guid>(type: "TEXT", nullable: false),
                version = table.Column<int>(type: "INTEGER", nullable: false),
                content = table.Column<string>(type: "TEXT", nullable: false),
                published_at = table.Column<long>(type: "INTEGER", nullable: false),
                published_by = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_challenge_snapshots", x => x.id);
                table.CheckConstraint("ck_challenge_snapshots_content_json", "json_valid(content)");
                table.ForeignKey(
                    name: "fk_admin_challenge_snapshots_admin_challenge_programs_program_id",
                    column: x => x.program_id,
                    principalTable: "admin_challenge_programs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_admin_challenge_days_program_id_position",
            table: "admin_challenge_days",
            columns: ProgramIdPositionColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_challenge_programs_key",
            table: "admin_challenge_programs",
            column: "key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_challenge_snapshots_program_id_version",
            table: "admin_challenge_snapshots",
            columns: ProgramIdVersionColumns,
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_challenge_days");

        migrationBuilder.DropTable(
            name: "admin_challenge_snapshots");

        migrationBuilder.DropTable(
            name: "admin_challenge_programs");
    }
}
