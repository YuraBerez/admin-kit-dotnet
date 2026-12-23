using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class QuizTables : Migration
{
    private static readonly string[] QuizIdClientIdColumns = ["quiz_id", "client_id"];
    private static readonly string[] QuizIdFieldKeyColumns = ["quiz_id", "field_key"];
    private static readonly string[] QuizIdPositionColumns = ["quiz_id", "position"];
    private static readonly string[] QuizIdVersionColumns = ["quiz_id", "version"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "admin_quizzes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                key = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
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
                table.PrimaryKey("pk_admin_quizzes", x => x.id);
                table.CheckConstraint("ck_quizzes_published_version", "(state = 'draft' AND published_version IS NULL) OR (state = 'published' AND published_version IS NOT NULL)");
                table.CheckConstraint("ck_quizzes_state", "state IN ('draft', 'published')");
            });

        migrationBuilder.CreateTable(
            name: "admin_quiz_snapshots",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                quiz_id = table.Column<Guid>(type: "TEXT", nullable: false),
                version = table.Column<int>(type: "INTEGER", nullable: false),
                content = table.Column<string>(type: "TEXT", nullable: false),
                published_at = table.Column<long>(type: "INTEGER", nullable: false),
                published_by = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_quiz_snapshots", x => x.id);
                table.CheckConstraint("ck_quiz_snapshots_content_json", "json_valid(content)");
                table.ForeignKey(
                    name: "fk_admin_quiz_snapshots_admin_quizzes_quiz_id",
                    column: x => x.quiz_id,
                    principalTable: "admin_quizzes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "admin_quiz_steps",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                quiz_id = table.Column<Guid>(type: "TEXT", nullable: false),
                position = table.Column<int>(type: "INTEGER", nullable: false),
                type = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                field_key = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                background_image_url = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                payload = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_quiz_steps", x => x.id);
                table.CheckConstraint("ck_quiz_steps_field_key", "(type = 'info' AND field_key IS NULL) OR (type <> 'info' AND field_key IS NOT NULL)");
                table.CheckConstraint("ck_quiz_steps_payload_json", "json_valid(payload)");
                table.CheckConstraint("ck_quiz_steps_type", "type IN ('info', 'single', 'multi', 'slider')");
                table.ForeignKey(
                    name: "fk_admin_quiz_steps_admin_quizzes_quiz_id",
                    column: x => x.quiz_id,
                    principalTable: "admin_quizzes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "admin_quiz_sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "TEXT", nullable: false),
                quiz_id = table.Column<Guid>(type: "TEXT", nullable: false),
                snapshot_id = table.Column<Guid>(type: "TEXT", nullable: false),
                client_id = table.Column<Guid>(type: "TEXT", nullable: false),
                created_at = table.Column<long>(type: "INTEGER", nullable: false),
                updated_at = table.Column<long>(type: "INTEGER", nullable: false),
                completed_at = table.Column<long>(type: "INTEGER", nullable: true),
                answers = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_quiz_sessions", x => x.id);
                table.CheckConstraint("ck_quiz_sessions_answers_json", "json_valid(answers)");
                table.ForeignKey(
                    name: "fk_admin_quiz_sessions_admin_quiz_snapshots_snapshot_id",
                    column: x => x.snapshot_id,
                    principalTable: "admin_quiz_snapshots",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_admin_quiz_sessions_admin_quizzes_quiz_id",
                    column: x => x.quiz_id,
                    principalTable: "admin_quizzes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_admin_quiz_sessions_quiz_id_client_id",
            table: "admin_quiz_sessions",
            columns: QuizIdClientIdColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_quiz_sessions_snapshot_id",
            table: "admin_quiz_sessions",
            column: "snapshot_id");

        migrationBuilder.CreateIndex(
            name: "ix_admin_quiz_snapshots_quiz_id_version",
            table: "admin_quiz_snapshots",
            columns: QuizIdVersionColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_admin_quiz_steps_quiz_id_field_key",
            table: "admin_quiz_steps",
            columns: QuizIdFieldKeyColumns,
            unique: true,
            filter: "field_key IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_admin_quiz_steps_quiz_id_position",
            table: "admin_quiz_steps",
            columns: QuizIdPositionColumns);

        migrationBuilder.CreateIndex(
            name: "ix_admin_quizzes_key",
            table: "admin_quizzes",
            column: "key",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_quiz_sessions");

        migrationBuilder.DropTable(
            name: "admin_quiz_steps");

        migrationBuilder.DropTable(
            name: "admin_quiz_snapshots");

        migrationBuilder.DropTable(
            name: "admin_quizzes");
    }
}
