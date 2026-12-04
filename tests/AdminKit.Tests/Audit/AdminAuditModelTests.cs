using AdminKit.Audit;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AdminKit.Tests.Audit;

public sealed class AdminAuditModelTests : IDisposable
{
    private readonly AdminKitDbContext _context = new(AdminKitDbContextOptions.Create(
        b => b.UseNpgsql("Host=localhost;Database=model_test", AdminKitDbContextOptions.ConfigureNpgsql),
        loggerFactory: null));

    // Risk R10: the ID and the time come from the database only; no code path sets them.
    [Fact]
    public void Id_and_time_are_generated_by_the_database()
    {
        var entity = _context.Model.FindEntityType(typeof(AdminAuditEntryRow))!;

        Assert.Equal(ValueGenerated.OnAdd, entity.FindProperty(nameof(AdminAuditEntryRow.Id))!.ValueGenerated);
        Assert.Equal(ValueGenerated.OnAdd, entity.FindProperty(nameof(AdminAuditEntryRow.OccurredAt))!.ValueGenerated);
        Assert.Equal("now()", entity.FindProperty(nameof(AdminAuditEntryRow.OccurredAt))!.GetDefaultValueSql());
    }

    [Fact]
    public void Table_has_the_planned_columns_and_indexes()
    {
        var entity = _context.Model.FindEntityType(typeof(AdminAuditEntryRow))!;

        Assert.Equal("audit_entries", entity.GetTableName());
        Assert.Equal(
            ["action", "actor_id", "actor_kind", "actor_name", "after", "attempt_id", "before", "correlation_id", "id", "ip", "module", "occurred_at", "outcome", "reason", "target_id", "target_type"],
            entity.GetProperties().Select(p => p.GetColumnName()).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["actor_id,id", "attempt_id", "correlation_id", "module,action,id", "occurred_at,id", "target_type,target_id,id"],
            entity.GetIndexes().Select(i => string.Join(',', i.Properties.Select(p => p.GetColumnName()))).Order(StringComparer.Ordinal));
        Assert.Equal("attempt_id IS NOT NULL", entity.GetIndexes().Single(i => i.Properties[0].Name == nameof(AdminAuditEntryRow.AttemptId)).GetFilter());
    }

    [Fact]
    public void The_check_constraint_uses_the_action_rule_of_the_writer()
    {
        var entity = _context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(AdminAuditEntryRow))!;

        Assert.Contains(entity.GetCheckConstraints(), c => c.Sql.Contains(AdminAuditValues.ActionPattern, StringComparison.Ordinal));
    }

    public void Dispose() => _context.Dispose();
}
