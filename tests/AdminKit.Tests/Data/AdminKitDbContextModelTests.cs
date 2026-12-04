using System.Text.RegularExpressions;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AdminKit.Tests.Data;

public sealed partial class AdminKitDbContextModelTests : IDisposable
{
    // No connection is opened: building the model and reading the migrations need no database.
    private readonly AdminKitDbContext _context = new(AdminKitDbContextOptions.Create(
        b => b.UseNpgsql("Host=localhost;Database=model_test", AdminKitDbContextOptions.ConfigureNpgsql),
        loggerFactory: null));

    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex SnakeCase();

    [Fact]
    public void Every_table_is_in_schema_admin()
    {
        var entityTypes = _context.Model.GetEntityTypes().ToList();

        Assert.NotEmpty(entityTypes);
        Assert.All(entityTypes, e => Assert.Equal("admin", e.GetSchema()));
    }

    [Fact]
    public void Every_name_is_snake_case()
    {
        foreach (var entityType in _context.Model.GetEntityTypes())
        {
            var table = entityType.GetTableName()!;
            var store = StoreObjectIdentifier.Table(table, entityType.GetSchema());
            Assert.Matches(SnakeCase(), table);
            Assert.All(entityType.GetProperties(), p => Assert.Matches(SnakeCase(), p.GetColumnName(store)!));
            Assert.All(entityType.GetKeys(), k => Assert.Matches(SnakeCase(), k.GetName()!));
            Assert.All(entityType.GetForeignKeys(), f => Assert.Matches(SnakeCase(), f.GetConstraintName()!));
            Assert.All(entityType.GetIndexes(), i => Assert.Matches(SnakeCase(), i.GetDatabaseName()!));
        }
    }

    [Fact]
    public void Settings_table_has_the_planned_columns()
    {
        var settings = _context.Model.FindEntityType(typeof(AdminSetting))!;
        var store = StoreObjectIdentifier.Table("settings", "admin");

        Assert.Equal("settings", settings.GetTableName());
        Assert.Equal("key", Assert.Single(settings.FindPrimaryKey()!.Properties).GetColumnName(store));
        Assert.Equal("jsonb", settings.FindProperty(nameof(AdminSetting.Value))!.GetColumnType());
        Assert.Equal("timestamp with time zone", settings.FindProperty(nameof(AdminSetting.UpdatedAt))!.GetColumnType());
        Assert.Equal("text", settings.FindProperty(nameof(AdminSetting.UpdatedBy))!.GetColumnType());
    }

    [Fact]
    public void Migrations_history_table_is_in_schema_admin()
    {
        var history = _context.GetService<IHistoryRepository>();
        var sql = history.GetCreateIfNotExistsScript();

        Assert.Contains("admin.__migrations_history", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Model_has_no_changes_without_a_migration()
    {
        Assert.NotEmpty(_context.Database.GetMigrations());
        Assert.False(_context.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Migrations_are_not_public()
    {
        var migrations = typeof(AdminKitDbContext).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Migration)) || t.IsSubclassOf(typeof(ModelSnapshot)));

        Assert.All(migrations, t => Assert.False(t.IsPublic, $"{t.Name} is public"));
    }

    public void Dispose() => _context.Dispose();
}
