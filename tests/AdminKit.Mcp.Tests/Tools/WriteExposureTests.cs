using System.Linq.Expressions;
using AdminKit.Mcp.Pipeline;
using Microsoft.EntityFrameworkCore;
using static AdminKit.Mcp.Tests.Tools.WriteWorld;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>Host code in a filter or a base scope: the read collector cannot see what it reads.</summary>
internal static class WriteRules
{
    public static bool Allowed(Scoped row) => row.Id > 0;

    public static bool AllowedHandled(Handled row) => row.Id > 0;

    public static bool AllowedId(int id) => id > 0;

    public static bool AllowedNote(string? note) => note != "x";

    public static bool AllowedTenant(int? tenant) => tenant == 1;
}

/// <summary>
/// The MCP-writable fields and the start checks of the write opt-ins (ADR-0024, amendment "entity write tools"): the
/// field rules, the foreign key rule from the EF model, the fields that a filter reads, the cascade of a delete, the
/// handler and the title checks. No database.
/// </summary>
public sealed class WriteExposureTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoNavigations = new Dictionary<string, IReadOnlyList<string>>();

    [Fact]
    public void The_write_world_starts_without_an_MCP_error()
    {
        Assert.Empty(Validate(Options));
    }

    [Fact]
    public void A_field_is_MCP_writable_only_by_every_rule_and_a_foreign_key_gets_its_target_from_the_EF_model()
    {
        var writes = Writes("items");

        Assert.Equal(
            ["address_city", "at", "category_id", "code", "count", "kind", "name", "owner_id", "price", "shelf_id", "sku"],
            writes.OnCreate.Order(StringComparer.Ordinal));
        Assert.Equal(writes.OnCreate.Order(StringComparer.Ordinal), writes.OnUpdate.Order(StringComparer.Ordinal));
        Assert.Equal(["category_id:categories", "owner_id:owners", "shelf_id:shelves"], writes.References.Select(r => $"{r.Key}:{r.Value.Key}").Order(StringComparer.Ordinal));
        Assert.Equal([typeof(long)], writes.TokenTypes);
    }

    [Fact]
    public void A_foreign_key_to_a_type_in_another_context_or_with_two_registrations_is_not_writable()
    {
        var far = Writes("items", farOwners: true);
        var twice = Writes("items", k => k.AddEntity<WriteDb, Owner>("owners_again", e =>
        {
            e.DisplayName = "Owners again";
            e.Column(o => o.Name);
        }));

        Assert.DoesNotContain("owner_id", far.OnCreate);
        Assert.DoesNotContain("owner_id", twice.OnCreate);
        Assert.Contains("category_id", twice.OnCreate);
    }

    [Fact]
    public void A_field_that_the_base_scope_reads_is_not_writable()
    {
        var writes = Writes("scoped");

        Assert.DoesNotContain("region", writes.OnUpdate);
        Assert.Contains("zone", writes.OnUpdate);
        Assert.Contains("name", writes.OnUpdate);
    }

    [Theory]
    [InlineData("cascaders", "CascadeChild (Cascade)")]
    [InlineData("nullers", "NullChild (SetNull, optional)")]
    [InlineData("meshes", "(Cascade)")]
    public void A_delete_opt_in_fails_at_start_when_a_dependent_cascades_or_is_set_to_null(string key, string dependent)
    {
        var errors = Validate(m => m.Entity(key, e => e.AllowActions($"entities.{key}.delete")), DeleteEntities);

        var error = Assert.Single(errors);
        Assert.Contains($"AllowActions(\"entities.{key}.delete\") is not allowed", error, StringComparison.Ordinal);
        Assert.Contains(dependent, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("keepers", "Loose (ClientSetNull, optional)")]
    [InlineData("holders", "Grip (ClientSetNull, optional)")]
    [InlineData("pins", "Tack (Restrict, optional)")]
    public void A_delete_opt_in_fails_at_start_when_EF_sets_a_tracked_optional_dependent_to_null(string key, string dependent)
    {
        var errors = Validate(m => m.Entity(key, e => e.AllowActions($"entities.{key}.delete")), AddDeleteBehaviors);

        var error = Assert.Single(errors);
        Assert.Contains($"AllowActions(\"entities.{key}.delete\") is not allowed", error, StringComparison.Ordinal);
        Assert.Contains(dependent, error, StringComparison.Ordinal);
        Assert.Contains("OnDelete(DeleteBehavior.ClientNoAction)", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_delete_opt_in_passes_for_an_optional_ClientNoAction_and_a_required_Restrict_dependent_with_an_Include()
    {
        Assert.Empty(Validate(m => m.Entity("anchors", e => e.AllowActions("entities.anchors.delete")).Entity("parents_included", e => e.AllowActions("entities.parents_included.delete")), AddDeleteBehaviors));
    }

    [Fact]
    public void A_delete_opt_in_passes_for_an_owned_type_and_for_a_restrict_dependent()
    {
        Assert.Empty(Validate(m => m.Entity("boxed", e => e.AllowActions("entities.boxed.delete")).Entity("parents", e => e.AllowActions("entities.parents.delete")), DeleteEntities));
    }

    [Fact]
    public void A_write_opt_in_on_a_handler_entity_needs_TrustHandler_and_TrustHandler_needs_a_handler()
    {
        var without = Validate(m => m.Entity("handled", e => e.AllowUpdate()));
        var with = Validate(m => m.Entity("handled", e => e.AllowUpdate().TrustHandler()));
        var noHandler = Validate(m => m.Entity("items", e => e.TrustHandler()));

        Assert.Contains(without, e => e.Contains("Call TrustHandler()", StringComparison.Ordinal) && e.Contains("field rules still apply", StringComparison.Ordinal));
        Assert.Empty(with);
        Assert.Contains(noHandler, e => e.Contains("TrustHandler() needs an entity with a write handler", StringComparison.Ordinal));
    }

    [Fact]
    public void A_title_that_crosses_fails_the_delete_and_the_restore_opt_ins()
    {
        var errors = Validate(
            m =>
            {
                m.ExcludeEntity("owners");
                m.Entity("trash", e => e.AllowActions("entities.trash.delete", "entities.trash.restore"));
            },
            k => k.AddEntity<WriteDb, Trash>("trash", e =>
            {
                e.DisplayName = "Trash";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
                e.Title(t => t.Owner!.Name);
                e.Column(t => t.Name);
                e.SoftDelete(t => t.DeletedAt, WriteDb.NotDeleted);
            }));

        Assert.Contains(errors, e => e.Contains("AllowActions(\"entities.trash.delete\") is not allowed: the title", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("AllowActions(\"entities.trash.restore\") is not allowed: the title", StringComparison.Ordinal));
    }

    [Fact]
    public void A_create_opt_in_fails_at_start_when_a_required_field_is_not_MCP_writable()
    {
        var errors = Validate(
            m => m.Entity("cats", e => e.AllowCreate()),
            k => k.AddEntity<WriteDb, Category>("cats", e =>
            {
                e.DisplayName = "Cats";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create;
                e.Column(c => c.Code);
                e.Field(c => c.Name).Sensitive();
                e.Field(c => c.Code);
            }));

        var error = Assert.Single(errors);
        Assert.Contains("AllowCreate() needs every required field, but MCP cannot write the field 'name': it is sensitive", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_base_scope_that_the_check_cannot_read_or_that_throws_fails_the_write_opt_ins_unless_the_handler_is_trusted()
    {
        static void Host(AdminKitBuilder k) => k
            .AddEntity<WriteDb, Scoped>("hostscoped", e =>
            {
                e.DisplayName = "Host scoped";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                e.Column(s => s.Name);
                e.Field(s => s.Name);
                e.Query(q => q.Where(s => WriteRules.Allowed(s)));
            })
            .AddEntity<WriteDb, Scoped>("throwing", e =>
            {
                e.DisplayName = "Throwing";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                e.Column(s => s.Name);
                e.Field(s => s.Name);
                e.Query(_ => throw new InvalidOperationException("no scope"));
            })
            .AddEntity<WriteDb, Handled>("handled_scoped", e =>
            {
                e.DisplayName = "Handled scoped";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                e.Column(h => h.Name);
                e.Field(h => h.Name);
                e.UseHandler<HandledHandler>();
                // Host code that gets a member, not the whole row: the collector cannot read the method, but it reads the member.
                e.Query(q => q.Where(h => WriteRules.AllowedId(h.Id)));
            });

        var errors = Validate(m => m.Entity("hostscoped", e => e.AllowUpdate()).Entity("throwing", e => e.AllowUpdate()).Entity("handled_scoped", e => e.AllowUpdate().TrustHandler()), Host);

        Assert.Contains(errors, e => e.StartsWith("AddMcp: Entity(\"hostscoped\"): a query filter or the base scope", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("AddMcp: Entity(\"throwing\"): a query filter or the base scope", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Contains("handled_scoped", StringComparison.Ordinal));

        // TrustHandler() waives the fallback, so the field is writable; without it the fallback refuses every field.
        var trusted = Writes("handled_scoped", Host, mcp: m => m.Entity("handled_scoped", e => e.AllowUpdate().TrustHandler()));
        var untrusted = Writes("hostscoped", Host, mcp: m => m.Entity("hostscoped", e => e.AllowUpdate()));
        Assert.True(trusted.TrustsHandler);
        Assert.Contains("name", trusted.OnUpdate);
        Assert.Empty(untrusted.OnUpdate);
    }

    [Fact]
    public void TrustHandler_waives_only_the_fallback_and_a_member_that_the_filter_reads_stays_refused()
    {
        static void Host(AdminKitBuilder k) => k.AddEntity<WriteDb, Handled>("handled_read", e =>
        {
            e.DisplayName = "Handled read";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(h => h.Name);
            e.Field(h => h.Name);
            e.Field(h => h.Note);
            e.UseHandler<HandledHandler>();

            // The host code comes first: the collector still reads the name after it.
            e.Query(q => q.Where(h => WriteRules.AllowedId(h.Id) && h.Name != "x"));
        });

        var writes = Writes("handled_read", Host, mcp: m => m.Entity("handled_read", e => e.AllowUpdate().TrustHandler()));

        Assert.DoesNotContain("name", writes.OnUpdate);
        Assert.Contains("note", writes.OnUpdate);
    }

    [Fact]
    public void TrustHandler_keeps_a_member_that_a_delegate_in_the_filter_reads_refused()
    {
        Func<string?, bool> host = note => note != "x";
        void Host(AdminKitBuilder k) => k.AddEntity<WriteDb, Handled>("handled_invoke", e =>
        {
            e.DisplayName = "Handled invoke";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(h => h.Name);
            e.Field(h => h.Name);
            e.Field(h => h.Note);
            e.UseHandler<HandledHandler>();
            e.Query(q => q.Where(h => host(h.Note)));
        });

        var writes = Writes("handled_invoke", Host, mcp: m => m.Entity("handled_invoke", e => e.AllowUpdate().TrustHandler()));
        var errors = Validate(m => m.Entity("handled_invoke", e => e.AllowUpdate().TrustHandler()), Host);

        Assert.DoesNotContain("note", writes.OnUpdate);
        Assert.Contains("name", writes.OnUpdate);
        Assert.DoesNotContain(errors, e => e.Contains("handled_invoke", StringComparison.Ordinal));
    }

    [Fact]
    public void TrustHandler_does_not_waive_a_delegate_that_gets_the_whole_row()
    {
        Func<Handled, bool> host = h => h.Id > 0;
        void Host(AdminKitBuilder k) => k.AddEntity<WriteDb, Handled>("handled_whole", e =>
        {
            e.DisplayName = "Handled whole";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(h => h.Name);
            e.Field(h => h.Name);
            e.Field(h => h.Note);
            e.UseHandler<HandledHandler>();
            e.Query(q => q.Where(h => host(h)));
        });

        var writes = Writes("handled_whole", Host, mcp: m => m.Entity("handled_whole", e => e.AllowUpdate().TrustHandler()));
        var errors = Validate(m => m.Entity("handled_whole", e => e.AllowUpdate().TrustHandler()), Host);

        Assert.Empty(writes.OnUpdate);
        Assert.Contains(errors, e => e.StartsWith("AddMcp: Entity(\"handled_whole\"): a query filter or the base scope (Query) of the entity gives the whole row", StringComparison.Ordinal)
            && e.Contains("TrustHandler() does not waive this", StringComparison.Ordinal));
    }

    [Fact]
    public void TrustHandler_does_not_waive_a_host_method_that_gets_the_whole_row()
    {
        static void Host(AdminKitBuilder k) => k.AddEntity<WriteDb, Handled>("handled_method", e =>
        {
            e.DisplayName = "Handled method";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(h => h.Name);
            e.Field(h => h.Name);
            e.Field(h => h.Note);
            e.UseHandler<HandledHandler>();
            e.Query(q => q.Where(h => WriteRules.AllowedHandled(h)));
        });

        var writes = Writes("handled_method", Host, mcp: m => m.Entity("handled_method", e => e.AllowUpdate().TrustHandler()));
        var errors = Validate(m => m.Entity("handled_method", e => e.AllowUpdate().TrustHandler()), Host);

        Assert.Empty(writes.OnUpdate);
        Assert.Contains(errors, e => e.StartsWith("AddMcp: Entity(\"handled_method\"): a query filter or the base scope (Query) of the entity gives the whole row", StringComparison.Ordinal)
            && e.Contains("TrustHandler() does not waive this", StringComparison.Ordinal));
    }

    [Fact]
    public void TrustHandler_keeps_a_member_that_a_host_method_gets_refused()
    {
        static void Host(AdminKitBuilder k) => k.AddEntity<WriteDb, Handled>("handled_member", e =>
        {
            e.DisplayName = "Handled member";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(h => h.Name);
            e.Field(h => h.Name);
            e.Field(h => h.Note);
            e.UseHandler<HandledHandler>();
            e.Query(q => q.Where(h => WriteRules.AllowedNote(h.Note)));
        });
        Expression<Func<Item, bool>> tenant = i => WriteRules.AllowedTenant(i.TenantId);

        var writes = Writes("handled_member", Host, mcp: m => m.Entity("handled_member", e => e.AllowUpdate().TrustHandler()));
        var errors = Validate(m => m.Entity("handled_member", e => e.AllowUpdate().TrustHandler()), Host);
        var reads = McpFilterReads.Collect(typeof(Item), [tenant], NoNavigations);

        Assert.DoesNotContain("note", writes.OnUpdate);
        Assert.Contains("name", writes.OnUpdate);
        Assert.DoesNotContain(errors, e => e.Contains("handled_member", StringComparison.Ordinal));
        Assert.True(reads.Unreadable);
        Assert.False(reads.WholeRow);
        Assert.Equal(["TenantId"], reads.Names);
    }

    [Fact]
    public void The_read_collector_reads_the_members_of_the_row_in_a_delegate_call()
    {
        Func<int?, bool> check = tenant => tenant == 1;
        Func<int, bool> number = n => n > 0;
        Func<Item, bool> whole = i => i.Id > 0;
        var navigations = new Dictionary<string, IReadOnlyList<string>> { ["Owner"] = ["OwnerId"] };
        Expression<Func<Item, bool>> tenant = i => check(i.TenantId);
        Expression<Func<Item, bool>> invoke = i => check.Invoke(i.Owner!.TenantId) && number(EF.Property<int>(i, "Version"));
        Expression<Func<Item, bool>> row = i => whole(i);

        var tenantReads = McpFilterReads.Collect(typeof(Item), [tenant], navigations);
        var invokeReads = McpFilterReads.Collect(typeof(Item), [invoke], navigations);
        var rowReads = McpFilterReads.Collect(typeof(Item), [row], navigations);

        Assert.True(tenantReads.Unreadable);
        Assert.False(tenantReads.WholeRow);
        Assert.Equal(["TenantId"], tenantReads.Names);
        Assert.False(invokeReads.WholeRow);
        Assert.Equal(["Owner", "OwnerId", "Version"], invokeReads.Names.Order(StringComparer.Ordinal));
        Assert.True(rowReads.Unreadable);
        Assert.True(rowReads.WholeRow);
    }

    [Fact]
    public void The_read_collector_reads_members_navigations_and_EF_Property_and_treats_other_subtrees_as_values()
    {
        var holder = new StrongBox(1);
        var navigations = new Dictionary<string, IReadOnlyList<string>> { ["Owner"] = ["OwnerId"] };
        Expression<Func<Item, bool>> member = i => i.TenantId == holder.Value;
        Expression<Func<Item, bool>> navigation = i => i.Owner!.TenantId == 1;
        Expression<Func<Item, bool>> property = i => EF.Property<int>(i, "Version") > 0 && i.Name.StartsWith("ab", StringComparison.Ordinal);
        Expression<Func<Item, bool>> value = i => holder.Value == 1;
        var query = new[] { new Item() }.AsQueryable().Where(i => i.Sku != null).Expression;

        var reads = McpFilterReads.Collect(typeof(Item), [member, navigation, property, value, query], navigations);

        Assert.False(reads.Unreadable);
        Assert.Equal(["Name", "Owner", "OwnerId", "Sku", "TenantId", "Version"], reads.Names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_read_collector_fails_closed_on_host_code_a_delegate_and_a_whole_row()
    {
        Func<Item, bool> host = i => i.Id > 0;
        var other = new Item();
        Expression<Func<Item, bool>> method = i => Host(i);
        Expression<Func<Item, bool>> invoke = i => host(i);
        Expression<Func<Item, bool>> row = i => i == other;
        Expression<Func<Item, bool>> safe = i => i.Name == "x";

        Assert.True(McpFilterReads.Collect(typeof(Item), [method], NoNavigations).Unreadable);
        Assert.True(McpFilterReads.Collect(typeof(Item), [method], NoNavigations).WholeRow);
        Assert.True(McpFilterReads.Collect(typeof(Item), [invoke], NoNavigations).Unreadable);
        Assert.True(McpFilterReads.Collect(typeof(Item), [row], NoNavigations).Unreadable);
        Assert.False(McpFilterReads.Collect(typeof(Item), [safe], NoNavigations).Unreadable);
        Assert.True(McpFilterReads.Unknown(typeof(Item)).Unreadable);
    }

    private static bool Host(Item item) => item.Count > 0;

    private static void DeleteEntities(AdminKitBuilder kit) => kit
        .AddEntity<WriteDb, Cascader>("cascaders", e =>
        {
            e.DisplayName = "Cascaders";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Column(c => c.Name);
        })
        .AddEntity<WriteDb, Nuller>("nullers", e =>
        {
            e.DisplayName = "Nullers";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Column(c => c.Name);
        })
        .AddEntity<WriteDb, Mesh>("meshes", e =>
        {
            e.DisplayName = "Meshes";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Column(c => c.Name);
        })
        .AddEntity<WriteDb, Boxed>("boxed", e =>
        {
            e.DisplayName = "Boxed";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Column(c => c.Name);
        });

    private sealed class StrongBox(int value)
    {
        public int Value { get; } = value;
    }
}
