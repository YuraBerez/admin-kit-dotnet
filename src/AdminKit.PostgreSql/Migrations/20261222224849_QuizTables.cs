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
                id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                published_version = table.Column<int>(type: "integer", nullable: true),
                last_version = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                version = table.Column<int>(type: "integer", nullable: false)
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
                id = table.Column<Guid>(type: "uuid", nullable: false),
                quiz_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                content = table.Column<string>(type: "jsonb", nullable: false),
                published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                published_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quiz_snapshots", x => x.id);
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
                id = table.Column<Guid>(type: "uuid", nullable: false),
                quiz_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                field_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                background_image_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                payload = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quiz_steps", x => x.id);
                table.CheckConstraint("ck_quiz_steps_field_key", "(type = 'info' AND field_key IS NULL) OR (type <> 'info' AND field_key IS NOT NULL)");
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
                id = table.Column<Guid>(type: "uuid", nullable: false),
                quiz_id = table.Column<Guid>(type: "uuid", nullable: false),
                snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                client_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                answers = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quiz_sessions", x => x.id);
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
