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
            name: "challenge_programs",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                key = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                default_locale = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                state = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                published_version = table.Column<int>(type: "int", nullable: true),
                last_version = table.Column<int>(type: "int", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                updated_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                version = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_challenge_programs", x => x.id);
                table.CheckConstraint("ck_challenge_programs_published_version", "(state = 'draft' AND published_version IS NULL) OR (state = 'published' AND published_version IS NOT NULL)");
                table.CheckConstraint("ck_challenge_programs_state", "state IN ('draft', 'published')");
            });

        migrationBuilder.CreateTable(
            name: "challenge_days",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                program_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                position = table.Column<int>(type: "int", nullable: false),
                art_key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                payload = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_challenge_days", x => x.id);
                table.CheckConstraint("ck_challenge_days_payload_json", "ISJSON(payload) = 1");
                table.ForeignKey(
                    name: "fk_challenge_days_challenge_programs_program_id",
                    column: x => x.program_id,
                    principalSchema: "admin",
                    principalTable: "challenge_programs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "challenge_snapshots",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                program_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                version = table.Column<int>(type: "int", nullable: false),
                content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                published_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                published_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_challenge_snapshots", x => x.id);
                table.CheckConstraint("ck_challenge_snapshots_content_json", "ISJSON(content) = 1");
                table.ForeignKey(
                    name: "fk_challenge_snapshots_challenge_programs_program_id",
                    column: x => x.program_id,
                    principalSchema: "admin",
                    principalTable: "challenge_programs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_challenge_days_program_id_position",
            schema: "admin",
            table: "challenge_days",
            columns: ProgramIdPositionColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_challenge_programs_key",
            schema: "admin",
            table: "challenge_programs",
            column: "key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_challenge_snapshots_program_id_version",
            schema: "admin",
            table: "challenge_snapshots",
            columns: ProgramIdVersionColumns,
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "challenge_days",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "challenge_snapshots",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "challenge_programs",
            schema: "admin");
    }
}
