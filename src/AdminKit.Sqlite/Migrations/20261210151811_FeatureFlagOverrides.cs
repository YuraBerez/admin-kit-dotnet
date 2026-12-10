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
            name: "admin_feature_flag_overrides",
            columns: table => new
            {
                key = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                value_schema = table.Column<string>(type: "TEXT", nullable: true),
                value_type = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                value = table.Column<string>(type: "TEXT", nullable: false),
                reason = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                updated_at = table.Column<long>(type: "INTEGER", nullable: false),
                updated_by = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                version = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_feature_flag_overrides", x => x.key);
                table.CheckConstraint("ck_feature_flag_overrides_kind", "kind IN ('declared', 'dynamic')");
                table.CheckConstraint("ck_feature_flag_overrides_value_schema", "(kind = 'declared' AND value_schema IS NULL) OR (kind = 'dynamic' AND value_schema IS NOT NULL)");
                table.CheckConstraint("ck_feature_flag_overrides_value_schema_json", "value_schema IS NULL OR json_valid(value_schema)");
                table.CheckConstraint("ck_feature_flag_overrides_value_type", "value_type IN ('bool', 'string', 'integer', 'number', 'json')");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_feature_flag_overrides");
    }
}
