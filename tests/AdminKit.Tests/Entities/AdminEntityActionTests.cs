using System.Net;
using AdminKit.Entities;
using AdminKit.Modules;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using FakeAuditLog = AdminKit.Tests.Modules.FakeAuditLog;
using FakeAuthorization = AdminKit.Tests.Modules.FakeAuthorization;
using FakeUnitOfWork = AdminKit.Tests.Modules.FakeUnitOfWork;

namespace AdminKit.Tests.Entities;

/// <summary>The actions on entity rows: the built-in delete and restore, host actions, their start checks, and the runner with entity targets (scope guard).</summary>
public sealed class AdminEntityActionTests
{
    private static readonly AdminActionDefinition<AdminEntityRef> Publish = new()
    {
        Id = "entities.item.publish",
        Title = "Publish",
        Permission = "entities.item.update",
        Scope = AdminActionScope.RowAndBulk,
        RunAsync = static (c, _) => Task.FromResult(AdminActionResult.Success(new { published = c.Target.Id })),
    };

    private readonly FakeAuthorization _authorization = new() { Granted = { "entities.item.read", "entities.item.update", "entities.item.delete" } };
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeEntityService _rows = new();

    [Fact]
    public async Task Delete_adds_a_bulk_delete_and_a_named_soft_delete_filter_adds_a_restore_row_action()
    {
        await using var kit = Kit(e => e.SoftDelete(p => p.DeletedAt, "SoftDelete"));
        await using var plain = Kit(e => e.SoftDelete(p => p.DeletedAt));
        await using var readOnly = Kit(e => e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update);

        Assert.Empty(kit.StartErrors());
        var actions = kit.Services.GetRequiredService<AdminModuleCatalog>().Actions;
        Assert.Equal(["entities.item.delete", "entities.item.restore", "entities.item.publish"], actions.Select(a => a.Action.Id));
        var delete = actions[0].Action;
        Assert.Equal((AdminActionScope.Bulk, "entities.item.delete", "item", true, true, true, false), (delete.Scope, delete.Permission, delete.EntityKey, delete.RequiresConfirmation, delete.RequiresReason, delete.ChecksItself, delete.OnDeletedRows));
        var restore = actions[1].Action;
        Assert.Equal((AdminActionScope.Row, "entities.item.delete", true, true), (restore.Scope, restore.Permission, restore.ChecksItself, restore.OnDeletedRows));
        Assert.Equal(("item", false), (actions[2].Action.EntityKey, actions[2].Action.ChecksItself));
        Assert.True(kit.Catalog.Find("item")!.CanRestore);
        Assert.False(plain.Catalog.Find("item")!.CanRestore);
        Assert.Equal(["entities.item.delete", "entities.item.publish"], plain.Services.GetRequiredService<AdminModuleCatalog>().Actions.Select(a => a.Action.Id));
        Assert.Equal(["entities.item.publish"], readOnly.Services.GetRequiredService<AdminModuleCatalog>().Actions.Select(a => a.Action.Id));
    }

    [Fact]
    public async Task An_entity_with_a_handler_has_the_bulk_delete_but_no_restore_and_no_deleted_rows()
    {
        await using var kit = Kit(e =>
        {
            e.SoftDelete(p => p.DeletedAt, "SoftDelete");
            e.UseHandler<ItemHandler>();
        });

        Assert.Empty(kit.StartErrors());
        Assert.False(kit.Catalog.Find("item")!.CanRestore);
        Assert.Equal(["entities.item.delete", "entities.item.publish"], kit.Services.GetRequiredService<AdminModuleCatalog>().Actions.Select(a => a.Action.Id));
    }

    [Fact]
    public async Task The_start_checks_the_id_the_entity_key_and_the_export_limits()
    {
        await using var kit = new EntityTestKit(b => b
            .AddModule(new LambdaModule("shop", m => m
                .AddPermission("shop.ship", "Ship", AdminBuiltInRoles.Admin)
                .AddAction(new AdminActionDefinition<AdminEntityRef> { Id = "shop.ship", Title = "Ship", Permission = "shop.ship", EntityKey = "order", RunAsync = Publish.RunAsync })
                .AddAction(new AdminActionDefinition<AdminEntityRef> { Id = "shop.pack", Title = "Pack", Permission = "shop.ship", EntityKey = "item", RunAsync = Publish.RunAsync })))
            .AddEntity<ShopDbContext, ShopItem>("item", e =>
            {
                e.DisplayName = "Items";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Export;
                e.ExportMaxRows = 0;
                e.ExportTimeout = TimeSpan.FromHours(2);
                e.Column(p => p.Name);
                e.AddAction(new AdminActionDefinition<AdminEntityRef> { Id = "entities.other.publish", Title = "Publish", Permission = "entities.item.read", RunAsync = Publish.RunAsync });
                e.AddAction(new AdminActionDefinition<AdminEntityRef> { Id = "entities.item.tag", Title = "Tag", Permission = "entities.item.read", EntityKey = "order", RunAsync = Publish.RunAsync });
            }));

        var errors = kit.StartErrors();

        Assert.Contains(errors, e => e.Contains("the action 'entities.other.publish' has an ID that is not valid. Use 'entities.item.<verb>'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the action 'entities.item.tag' has the entity key 'order'. Leave it null or use 'item'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("the action 'shop.ship' has the entity key 'order', which is not registered", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Contains("'shop.pack'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("ExportMaxRows is 0. Use 1 to 1000000.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("ExportTimeout is 02:00:00. Use 1 second to 1 hour.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_host_action_runs_for_a_row_in_scope_after_the_guard_and_is_audited_with_the_entity_target()
    {
        await using var kit = Kit();
        var runner = Runner(kit);

        var run = await runner.RunAsync("entities.item.publish", new AdminEntityRef("item", "7"), null);

        Assert.Equal(AdminActionStatus.Succeeded, run.Status);
        Assert.Equal(["7"], _rows.Guarded);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("entities.item.publish", "entities.item", "7"), (entry.Entry.Action, entry.Entry.TargetType, entry.Entry.TargetId));
        Assert.Equal(AdminAuditOutcome.Succeeded, entry.Result!.Outcome);
        Assert.Equal(["entities.item.update", "entities.item.read"], _authorization.CheckedInUnit);
    }

    [Fact]
    public async Task A_target_outside_the_scope_is_failed_not_found_and_the_action_is_not_called()
    {
        var called = new List<string>();
        await using var kit = Kit(e => e.AddAction(new AdminActionDefinition<AdminEntityRef>
        {
            Id = "entities.item.archive",
            Title = "Archive",
            Permission = "entities.item.update",
            Scope = AdminActionScope.Bulk,
            RunAsync = (c, _) =>
            {
                called.Add(c.Target.Id);
                return Task.FromResult(AdminActionResult.Success());
            },
        }));
        var runner = Runner(kit);
        _rows.InScope = ["1"];

        var bulk = await runner.RunBulkAsync<AdminEntityRef>("entities.item.archive", [new("item", "1"), new("item", "2")], null);

        Assert.Equal(["1"], called);
        Assert.Equal([AdminActionStatus.Succeeded, AdminActionStatus.Failed], bulk.Runs.Select(r => r.Status));
        Assert.Equal("EntityWriteNotFound", bulk.Runs[1].Message);
        Assert.Equal([null, "not_found"], _audit.Entries.Select(e => e.Result!.Reason));
    }

    [Fact]
    public async Task A_row_of_another_or_an_unknown_entity_or_a_user_target_is_refused_before_any_check()
    {
        await using var kit = Kit();
        var runner = Runner(kit);

        Assert.Equal(AdminActionRefusal.Target, (await runner.RunAsync("entities.item.publish", new AdminEntityRef("order", "7"), null)).Refusal);
        Assert.Equal(AdminActionRefusal.Target, (await runner.RunAsync("entities.item.publish", new AdminEntityRef("item", ""), null)).Refusal);
        Assert.Equal(AdminActionRefusal.Target, (await runner.RunAsync("entities.item.publish", new AdminEntityRef("item", new string('1', 201)), null)).Refusal);
        Assert.Equal(AdminActionRefusal.Target, (await runner.RunAsync("entities.item.publish", new AdminUserRef("item", "7"), null)).Refusal);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_rows.Guarded);
        Assert.Empty(_authorization.CheckedInUnit);
    }

    [Fact]
    public async Task Without_read_the_entity_action_is_denied_and_nothing_runs()
    {
        await using var kit = Kit();
        var runner = Runner(kit);
        _authorization.Granted.Remove("entities.item.read");

        var run = await runner.RunAsync("entities.item.publish", new AdminEntityRef("item", "7"), null);

        Assert.Equal(AdminActionStatus.Forbidden, run.Status);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_rows.Guarded);
    }

    [Fact]
    public async Task The_built_in_delete_calls_the_service_without_the_runner_guard_or_audit_and_maps_its_result()
    {
        await using var kit = Kit();
        var runner = Runner(kit);
        _rows.WriteResult = AdminEntityWriteResult.InUse();

        var bulk = await runner.RunBulkAsync<AdminEntityRef>("entities.item.delete", [new("item", "7"), new("item", "7")], "duplicates");
        var noReason = await runner.RunBulkAsync<AdminEntityRef>("entities.item.delete", [new("item", "8")], null);
        var row = await runner.RunAsync("entities.item.delete", new AdminEntityRef("item", "8"), "x");

        var write = Assert.Single(_rows.Writes);
        Assert.Equal(("delete", "7", "duplicates"), (write.Operation, write.Id, write.Reason));
        Assert.Equal((AdminActionStatus.Failed, "EntityWriteInUse"), (bulk.Runs[0].Status, bulk.Runs[0].Message));
        Assert.Empty(_audit.Entries);
        Assert.Empty(_rows.Guarded);
        Assert.Equal(AdminActionRefusal.Reason, noReason.Refusal);
        Assert.Equal(AdminActionRefusal.Scope, row.Refusal);
    }

    [Fact]
    public async Task The_built_in_restore_maps_success_and_a_timeout()
    {
        await using var kit = Kit(e => e.SoftDelete(p => p.DeletedAt, "SoftDelete"));
        var runner = Runner(kit);

        var restored = await runner.RunAsync("entities.item.restore", new AdminEntityRef("item", "7"), "mistake");
        _rows.WriteThrow = new AdminEntityException("item", "restore", timedOut: true);
        var timedOut = await runner.RunAsync("entities.item.restore", new AdminEntityRef("item", "7"), "mistake");

        Assert.Equal((AdminActionStatus.Succeeded, "EntityRestoredDone"), (restored.Status, restored.Message));
        Assert.Equal((AdminActionStatus.Failed, "EntityWriteTimeout"), (timedOut.Status, timedOut.Message));
        Assert.Equal(["restore", "restore"], _rows.Writes.Select(w => w.Operation));
    }

    [Theory]
    [InlineData("succeeded", true, "EntityDeletedDone")]
    [InlineData("not_found", false, "EntityWriteNotFound")]
    [InlineData("conflict", false, "EntityWriteConflict")]
    [InlineData("duplicate", false, "EntityWriteDuplicate")]
    [InlineData("invalid", false, "EntityWriteInvalid")]
    [InlineData("rejected", false, "Open orders.")]
    [InlineData("rejected_default", false, "EntityWriteRejected")]
    public void A_write_result_maps_to_an_action_result(string status, bool succeeded, string message)
    {
        var result = status switch
        {
            "succeeded" => AdminEntityWriteResult.Success("1"),
            "not_found" => AdminEntityWriteResult.NotFound(),
            "conflict" => AdminEntityWriteResult.Conflict(),
            "duplicate" => AdminEntityWriteResult.Duplicate(),
            "rejected" => AdminEntityWriteResult.Rejected("Open orders."),
            "rejected_default" => AdminEntityWriteResult.Rejected(null!),
            _ => AdminEntityWriteResult.Invalid(new Dictionary<string, string>()),
        };

        var mapped = AdminEntityActions.Result(result, "EntityDeletedDone");

        Assert.Equal((succeeded, message), (mapped.Succeeded, mapped.Message));
    }

    private static EntityTestKit Kit(Action<AdminEntityOptions<ShopItem>>? configure = null) => EntityTestKit.Items(e =>
    {
        e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update | AdminEntityOperations.Delete;
        e.Column(p => p.Name);
        e.Field(p => p.Name);
        e.AddAction(Publish);
        configure?.Invoke(e);
    });

    private AdminActionRunner Runner(EntityTestKit kit)
    {
        var catalog = kit.Services.GetRequiredService<AdminModuleCatalog>();
        var services = new ServiceCollection()
            .AddSingleton(kit.Catalog)
            .AddSingleton<IAdminEntityService>(_rows)
            .BuildServiceProvider();
        _authorization.UnitOfWork = _unitOfWork;
        return new AdminActionRunner(catalog, _authorization, _unitOfWork, _audit, new Context(), services, new ListLogger<AdminActionRunner>());
    }

    private sealed class Context : IAdminContext
    {
        public AdminActor Actor { get; } = new("admin-1", "Admin One", AdminActorKind.Admin);

        public bool IsMfaSession => true;

        public IPAddress? RemoteIp => null;

        public string CorrelationId => "c";
    }
}

public sealed class ItemHandler : IAdminEntityHandler<ShopItem>
{
    public Task<AdminEntityResult> CreateAsync(AdminEntityChange<ShopItem> change, CancellationToken cancellationToken) => Task.FromResult(AdminEntityResult.Success("1"));

    public Task<AdminEntityResult> UpdateAsync(AdminEntityChange<ShopItem> change, CancellationToken cancellationToken) => Task.FromResult(AdminEntityResult.Success());

    public Task<AdminEntityResult> DeleteAsync(AdminEntityChange<ShopItem> change, CancellationToken cancellationToken) => Task.FromResult(AdminEntityResult.Success());
}
