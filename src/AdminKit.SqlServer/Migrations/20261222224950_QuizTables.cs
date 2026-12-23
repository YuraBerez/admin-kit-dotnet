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
            name: "quizzes",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                key = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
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
                table.PrimaryKey("pk_quizzes", x => x.id);
                table.CheckConstraint("ck_quizzes_published_version", "(state = 'draft' AND published_version IS NULL) OR (state = 'published' AND published_version IS NOT NULL)");
                table.CheckConstraint("ck_quizzes_state", "state IN ('draft', 'published')");
            });

        migrationBuilder.CreateTable(
            name: "quiz_snapshots",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                quiz_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                version = table.Column<int>(type: "int", nullable: false),
                content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                published_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                published_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quiz_snapshots", x => x.id);
                table.CheckConstraint("ck_quiz_snapshots_content_json", "ISJSON(content) = 1");
                table.ForeignKey(
                    name: "fk_quiz_snapshots_quizzes_quiz_id",
                    column: x => x.quiz_id,
                    principalSchema: "admin",
                    principalTable: "quizzes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "quiz_steps",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                quiz_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                position = table.Column<int>(type: "int", nullable: false),
                type = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                field_key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                title = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                background_image_url = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                payload = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quiz_steps", x => x.id);
                table.CheckConstraint("ck_quiz_steps_field_key", "(type = 'info' AND field_key IS NULL) OR (type <> 'info' AND field_key IS NOT NULL)");
                table.CheckConstraint("ck_quiz_steps_payload_json", "ISJSON(payload) = 1");
                table.CheckConstraint("ck_quiz_steps_type", "type IN ('info', 'single', 'multi', 'slider')");
                table.ForeignKey(
                    name: "fk_quiz_steps_quizzes_quiz_id",
                    column: x => x.quiz_id,
                    principalSchema: "admin",
                    principalTable: "quizzes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "quiz_sessions",
            schema: "admin",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                quiz_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                snapshot_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                client_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                answers = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quiz_sessions", x => x.id);
                table.CheckConstraint("ck_quiz_sessions_answers_json", "ISJSON(answers) = 1");
                table.ForeignKey(
                    name: "fk_quiz_sessions_quiz_snapshots_snapshot_id",
                    column: x => x.snapshot_id,
                    principalSchema: "admin",
                    principalTable: "quiz_snapshots",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_quiz_sessions_quizzes_quiz_id",
                    column: x => x.quiz_id,
                    principalSchema: "admin",
                    principalTable: "quizzes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_quiz_sessions_quiz_id_client_id",
            schema: "admin",
            table: "quiz_sessions",
            columns: QuizIdClientIdColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_quiz_sessions_snapshot_id",
            schema: "admin",
            table: "quiz_sessions",
            column: "snapshot_id");

        migrationBuilder.CreateIndex(
            name: "ix_quiz_snapshots_quiz_id_version",
            schema: "admin",
            table: "quiz_snapshots",
            columns: QuizIdVersionColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_quiz_steps_quiz_id_field_key",
            schema: "admin",
            table: "quiz_steps",
            columns: QuizIdFieldKeyColumns,
            unique: true,
            filter: "field_key IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_quiz_steps_quiz_id_position",
            schema: "admin",
            table: "quiz_steps",
            columns: QuizIdPositionColumns);

        migrationBuilder.CreateIndex(
            name: "ix_quizzes_key",
            schema: "admin",
            table: "quizzes",
            column: "key",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "quiz_sessions",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "quiz_steps",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "quiz_snapshots",
            schema: "admin");

        migrationBuilder.DropTable(
            name: "quizzes",
            schema: "admin");
    }
}
