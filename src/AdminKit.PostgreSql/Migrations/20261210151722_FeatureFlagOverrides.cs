using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AdminKit.Data.Migrations;

/// <inheritdoc />
internal partial class FeatureFlagOverrides : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "feature_flag_overrides",
            schema: "admin",
            columns: table => new
            {
                key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                value_schema = table.Column<string>(type: "jsonb", nullable: true),
                value_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                value = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                version = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_feature_flag_overrides", x => x.key);
                table.CheckConstraint("ck_feature_flag_overrides_kind", "kind IN ('declared', 'dynamic')");
                table.CheckConstraint("ck_feature_flag_overrides_value_schema", "(kind = 'declared' AND value_schema IS NULL) OR (kind = 'dynamic' AND value_schema IS NOT NULL)");
                table.CheckConstraint("ck_feature_flag_overrides_value_type", "value_type IN ('bool', 'string', 'integer', 'number', 'json')");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "feature_flag_overrides",
            schema: "admin");
    }
}
