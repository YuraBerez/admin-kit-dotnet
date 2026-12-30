using System.Text.Json;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tools;
using ModelContextProtocol.Client;
using static AdminKit.Mcp.Tests.Tools.WriteWorld;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>
/// The entity write tools over a real SDK client (ADR-0024, amendment "entity write tools"): the gates, the preview,
/// the MCP-writable fields, the foreign key scopes, the results without host text, the actions and the audit.
/// </summary>
public sealed class EntityWriteToolTests
{
    private static readonly string[] ArrayValue = ["a"];

    private static readonly string[] WriteTools = [EntityWriteTools.CreateName, EntityWriteTools.UpdateName, EntityWriteTools.ActionName];

    private static Dictionary<string, object?> Desk(string name = "Desk") => new() { ["name"] = name, ["count"] = 2, ["price"] = 3.5, ["kind"] = "Plain" };

    private static async Task<JsonElement> DataAsync(McpClient client, string tool, Dictionary<string, object?> args)
    {
        var (result, json) = await CallAsync(client, tool, args);
        Assert.False(result.IsError ?? false, json.GetRawText());
        return json.GetProperty("data");
    }

    private static async Task<JsonElement> ErrorAsync(McpClient client, string tool, Dictionary<string, object?> args)
    {
        var (result, json) = await CallAsync(client, tool, args);
        Assert.True(result.IsError, json.GetRawText());
        return json.GetProperty("error");
    }

    private static string? Code(JsonElement error) => error.GetProperty("code").GetString();

    private static string? Argument(JsonElement error) => error.TryGetProperty("argument", out var a) ? a.GetString() : null;

    private static async Task<List<Audit.AdminAuditEntryRow>> AuditAsync(McpHost host, string action) => await TokenWorld.AuditAsync(host.Services, action);

    [Fact]
    public async Task The_write_tools_are_listed_for_the_opt_ins_and_never_for_a_read_only_token()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await using var readOnly = await host.McpClientAsync(McpHost.Endpoint, McpHost.ReadOnlyToken);

        var listed = (await client.ListToolsAsync()).Select(t => t.Name).ToList();
        var listedReadOnly = (await readOnly.ListToolsAsync()).Select(t => t.Name).ToList();
        var refused = await ErrorAsync(readOnly, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "x" }, "v1.AA"));

        Assert.All(WriteTools, t => Assert.Contains(t, listed));
        Assert.All(WriteTools, t => Assert.DoesNotContain(t, listedReadOnly));
        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, Code(refused));
        var tools = (await client.ListToolsAsync()).Where(t => WriteTools.Contains(t.Name)).ToList();
        Assert.All(tools, t => Assert.False(t.ProtocolTool.Annotations?.ReadOnlyHint ?? true));
        Assert.True(tools.Single(t => t.Name == EntityWriteTools.UpdateName).ProtocolTool.Annotations?.DestructiveHint);
        Assert.False(tools.Single(t => t.Name == EntityWriteTools.CreateName).ProtocolTool.Annotations?.DestructiveHint);
    }

    [Fact]
    public async Task A_host_without_write_opt_ins_lists_no_write_tool_and_refuses_a_call_by_name()
    {
        await using var host = await McpHost.StartAsync(admin: k => k.AddShop(), services: s => s.AddScoped<Tokens.IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var listed = (await client.ListToolsAsync()).Select(t => t.Name).ToList();
        var refused = await ErrorAsync(client, EntityWriteTools.CreateName, Create("products", new() { ["name"] = "x" }));

        Assert.All(WriteTools, t => Assert.DoesNotContain(t, listed));
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, Code(refused));
    }

    [Fact]
    public async Task Unknown_excluded_and_not_opted_in_entities_and_actions_are_refused()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);

        var unknown = await ErrorAsync(client, EntityWriteTools.CreateName, Create("nothing", Desk()));
        var excluded = await ErrorAsync(client, EntityWriteTools.CreateName, Create("hiddens", new() { ["label"] = "x" }));
        var notOptedIn = await ErrorAsync(client, EntityWriteTools.CreateName, Create("owners", new() { ["name"] = "x" }));
        var noUpdate = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("bins", "1", new() { ["name"] = "x" }, "v1.AA"));
        var noAction = await ErrorAsync(client, EntityWriteTools.ActionName, Action("items", "entities.items.delete", ["1"]));

        Assert.Equal(AdminMcpErrorCodes.EntityNotFound, Code(unknown));
        Assert.Equal(unknown.GetRawText(), excluded.GetRawText());
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, Code(notOptedIn));
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, Code(noUpdate));
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, Code(noAction));
        Assert.Equal(["failed", "failed", "failed", "failed", "failed"], (await AuditAsync(host, McpAuditActions.ToolCall)).Select(e => e.Outcome));
    }

    [Fact]
    public async Task An_admin_without_the_permission_of_the_verb_gets_missing_permission_and_nothing_changes()
    {
        await using var host = await StartAsync();
        await StoreHost.AsAdminAsync(host, "adminkit_mcp.use", "entities.items.read", "entities.handled.read", "entities.handled.update");
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var refused = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "Taken" }, McpVersion.Encode([5L])!));

        Assert.Equal(AdminMcpErrorCodes.MissingPermission, Code(refused));
        Assert.Equal("Lamp", (await RowAsync<Item>(host, 1))!.Name);
    }

    [Fact]
    public async Task Outside_the_MFA_window_a_sensitive_verb_is_mfa_required_before_any_value_check()
    {
        await using var host = await StartAsync();
        await using var plain = await host.McpClientAsync(McpHost.Endpoint);
        await using var mfa = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);
        var args = Create("items", new() { ["zz_unknown"] = 1 });

        var outside = await ErrorAsync(plain, EntityWriteTools.CreateName, args);
        var inside = await ErrorAsync(mfa, EntityWriteTools.CreateName, args);

        Assert.Equal(AdminMcpErrorCodes.MfaRequired, Code(outside));
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Code(inside));
        Assert.Null(Argument(inside));
    }

    [Fact]
    public async Task The_reason_and_confirm_are_required_and_every_shape_error_is_invalid_argument()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);

        Dictionary<string, object?> Without(string key)
        {
            var args = Create("items", Desk());
            args.Remove(key);
            return args;
        }

        var cases = new (Dictionary<string, object?> Args, string? Argument)[]
        {
            (Without("reason"), "reason"),
            (Without("confirm"), "confirm"),
            (Without("values"), "values"),
            (Create("items", Desk(), reason: new string('r', 1001)), "reason"),
            (Create("items", Desk(), reason: "   "), "reason"),
            (Create("items", []), "values"),
            (Create("items", Enumerable.Range(0, 51).ToDictionary(i => $"k{i}", i => (object?)i)), "values"),
            (Create("items", new() { ["Name"] = "upper" }), "values"),
            (new(Create("items", Desk())) { ["extra"] = 1 }, null),
            (new(Create("items", Desk())) { ["confirm"] = "yes" }, "confirm"),
        };

        foreach (var (args, argument) in cases)
        {
            var error = await ErrorAsync(client, EntityWriteTools.CreateName, args);
            Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Code(error));
            Assert.Equal(argument, Argument(error));
        }

        Assert.Equal(2, await CountAsync<Item>(host));
    }

    [Fact]
    public async Task A_create_preview_saves_nothing_and_writes_only_the_call_entry()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);
        var saves = Saves(host);

        var data = await DataAsync(client, EntityWriteTools.CreateName, Create("items", Desk(), confirm: false));

        Assert.Equal("preview", data.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("id").ValueKind);
        Assert.Equal(["name", "count", "price", "kind"], data.GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(saves, Saves(host));
        Assert.Equal(2, await CountAsync<Item>(host));
        Assert.Empty(await AuditAsync(host, "entities.items.create"));
        var call = Assert.Single(await AuditAsync(host, McpAuditActions.ToolCall));
        using var after = JsonDocument.Parse(call.After!);
        Assert.True(after.RootElement.GetProperty("preview").GetBoolean());
        Assert.Equal("preview", after.RootElement.GetProperty("status").GetString());
        Assert.Equal("items", after.RootElement.GetProperty("entity").GetString());
    }

    [Fact]
    public async Task A_create_saves_once_and_its_service_entry_and_call_entry_share_the_correlation()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);
        var saves = Saves(host);

        var data = await DataAsync(client, EntityWriteTools.CreateName, Create("items", new(Desk()) { ["owner_id"] = 1, ["address_city"] = "Lviv", ["at"] = "2026-12-30T10:00:00+02:00" }));

        Assert.Equal("succeeded", data.GetProperty("status").GetString());
        var id = int.Parse(data.GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        var row = (await RowAsync<Item>(host, id))!;
        Assert.Equal(("Desk", 2, 3.5m, 1, "Lviv"), (row.Name, row.Count, row.Price, row.OwnerId!.Value, row.Address!.City));
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero), row.At);
        Assert.Equal(saves + 1, Saves(host));
        var service = (await AuditAsync(host, "entities.items.create")).Single(e => e.Outcome == "succeeded");
        var call = Assert.Single(await AuditAsync(host, McpAuditActions.ToolCall));
        Assert.Equal("mcp", service.Via);
        Assert.Equal("agent change", service.Reason);
        Assert.Equal(call.CorrelationId, service.CorrelationId);
        Assert.DoesNotContain("Desk", service.After ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("Lviv", call.After ?? string.Empty, StringComparison.Ordinal);
        using var after = JsonDocument.Parse(call.After!);
        Assert.False(after.RootElement.GetProperty("preview").GetBoolean());
        Assert.Equal([id.ToString(System.Globalization.CultureInfo.InvariantCulture)], after.RootElement.GetProperty("ids").EnumerateArray().Select(i => i.GetString()));
    }

    [Fact]
    public async Task An_update_preview_saves_nothing_and_the_commit_changes_the_row_once()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var version = await VersionAsync(client, "items", "1");
        var saves = Saves(host);

        var preview = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "Desk lamp" }, version, confirm: false));
        Assert.Equal(saves, Saves(host));
        Assert.Equal("Lamp", (await RowAsync<Item>(host, 1))!.Name);
        Assert.Empty(await AuditAsync(host, "entities.items.update"));
        var commit = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "Desk lamp" }, version));

        Assert.Equal(("preview", "1"), (preview.GetProperty("status").GetString(), preview.GetProperty("id").GetString()));
        Assert.Equal("succeeded", commit.GetProperty("status").GetString());
        Assert.Equal(saves + 1, Saves(host));
        Assert.Equal("Desk lamp", (await RowAsync<Item>(host, 1))!.Name);
    }

    [Fact]
    public async Task A_bad_or_stale_version_is_a_conflict_and_a_missing_version_is_an_invalid_argument()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var saves = Saves(host);

        foreach (var version in new[] { McpVersion.Encode([4L])!, "v1.!!", "v2.AAAA", McpVersion.Encode([5L, 5L])!, McpVersion.Encode([5])!, McpVersion.Encode([null])! })
        {
            var data = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "Taken" }, version));
            Assert.Equal("conflict", data.GetProperty("status").GetString());
        }

        var args = Update("items", "1", new() { ["name"] = "Taken" }, "v1.AA");
        args.Remove("version");
        var missing = await ErrorAsync(client, EntityWriteTools.UpdateName, args);
        var good = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "Mine" }, McpVersion.Encode([5L])!));

        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "version"), (Code(missing), Argument(missing)));
        Assert.Equal("succeeded", good.GetProperty("status").GetString());
        Assert.Equal(saves + 1, Saves(host));
    }

    [Fact]
    public async Task Invalid_values_give_fixed_codes_without_host_text_in_the_preview_and_the_commit()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await using var mfa = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);
        var version = McpVersion.Encode([5L])!;
        var fields = new Dictionary<string, object?> { ["name"] = new string('n', 41), ["count"] = 101, ["code"] = "abc", ["price"] = 12345.5 };

        var (_, preview) = await CallAsync(client, EntityWriteTools.UpdateName, Update("items", "1", fields, version, confirm: false));
        var (_, commit) = await CallAsync(client, EntityWriteTools.UpdateName, Update("items", "1", fields, version));
        var rule = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "bad" }, version));
        var row = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "row-bad" }, version));
        var required = await DataAsync(mfa, EntityWriteTools.CreateName, Create("items", new() { ["count"] = 1, ["price"] = 1, ["kind"] = "Plain" }));

        var errors = commit.GetProperty("data").GetProperty("errors");
        Assert.Equal("invalid", commit.GetProperty("data").GetProperty("status").GetString());
        Assert.Equal(("too_long", "range", "pattern", "precision"), (errors.GetProperty("name").GetString(), errors.GetProperty("count").GetString(), errors.GetProperty("code").GetString(), errors.GetProperty("price").GetString()));
        Assert.Equal(errors.GetRawText(), preview.GetProperty("data").GetProperty("errors").GetRawText());
        Assert.Equal("rule", rule.GetProperty("errors").GetProperty("name").GetString());
        Assert.Equal("rule", row.GetProperty("errors").GetProperty("row").GetString());
        Assert.Equal("required", required.GetProperty("errors").GetProperty("name").GetString());
        Assert.All(new[] { preview.GetRawText(), commit.GetRawText(), rule.GetRawText(), row.GetRawText() }, t => Assert.DoesNotContain(RuleMarker, t, StringComparison.Ordinal));
        Assert.Equal("Lamp", (await RowAsync<Item>(host, 1))!.Name);
    }

    [Fact]
    public async Task Mass_assignment_of_a_key_that_MCP_may_not_write_is_an_invalid_argument_without_echo()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var version = McpVersion.Encode([5L])!;
        var saves = Saves(host);

        // A key that describe_entity shows is named; any other key is agent text and is not echoed.
        var cases = new (string Key, object? Value, string? Argument)[]
        {
            ("zz_unknown", "x", null),
            ("id", 9, null),
            ("lines", "x", null),
            ("deleted_at", "2026-01-01T00:00:00Z", null),
            ("version", 6, "changes.version"),
            ("label", "x", "changes.label"),
            ("secret", "x", "changes.secret"),
            ("tenant_id", 2, "changes.tenant_id"),
            ("shout", "x", "changes.shout"),
            ("hidden_id", 1, "changes.hidden_id"),
            ("lot_a", 1, "changes.lot_a"),
            ("category_code", "O", "changes.category_code"),
        };

        foreach (var (key, value, argument) in cases)
        {
            var (_, json) = await CallAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = "Taken", [key] = value }, version));
            Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Code(json.GetProperty("error")));
            Assert.Equal(argument, Argument(json.GetProperty("error")));
            if (argument is null)
            {
                Assert.DoesNotContain($"\"{key}\"", json.GetRawText(), StringComparison.Ordinal);
                Assert.DoesNotContain("." + key, json.GetRawText(), StringComparison.Ordinal);
            }
        }

        var row = (await RowAsync<Item>(host, 1))!;
        Assert.Equal(("Lamp", null, 1), (row.Name, row.Secret, row.TenantId!.Value));
        Assert.Equal(saves, Saves(host));
    }

    [Fact]
    public async Task A_nested_object_or_an_array_as_a_value_is_refused_and_the_host_setter_never_runs()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var version = McpVersion.Encode([5L])!;

        var nested = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = new Dictionary<string, object?> { ["a"] = 1 } }, version));
        var array = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["name"] = ArrayValue }, version));
        var navigation = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["address"] = "x" }, version));
        var setter = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["shout"] = "secret-by-setter" }, version, confirm: false));

        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "changes.name"), (Code(nested), Argument(nested)));
        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "changes.name"), (Code(array), Argument(array)));
        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, null), (Code(navigation), Argument(navigation)));
        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "changes.shout"), (Code(setter), Argument(setter)));
        Assert.Null((await RowAsync<Item>(host, 1))!.Secret);
    }

    [Fact]
    public async Task A_sensitive_field_is_not_writable_also_with_the_reveal_opt_in()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var describe = await DataAsync(client, "describe_entity", new() { ["entity"] = "items" });
        var secret = describe.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("key").GetString() == "secret");
        var error = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["secret"] = "overwrite" }, McpVersion.Encode([5L])!));

        Assert.True(describe.GetProperty("access").GetProperty("reveal").GetBoolean());
        Assert.False(secret.GetProperty("writable_on_update").GetBoolean());
        Assert.Equal("changes.secret", Argument(error));
    }

    [Fact]
    public async Task A_foreign_key_to_a_row_outside_the_scope_of_its_target_is_reference_not_found_and_nothing_is_saved()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var version = McpVersion.Encode([5L])!;
        var saves = Saves(host);

        // Another tenant's owner (a NoReference field), another tenant's category (a reference with a title), a shelf outside its base scope (no title).
        foreach (var (key, value) in new (string, object?)[] { ("owner_id", 2), ("category_id", 2), ("shelf_id", 2), ("owner_id", 999) })
        {
            foreach (var confirm in new[] { false, true })
            {
                var data = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { [key] = value }, version, confirm));
                Assert.Equal("invalid", data.GetProperty("status").GetString());
                Assert.Equal("reference_not_found", data.GetProperty("errors").GetProperty(key).GetString());
            }
        }

        Assert.Equal(saves, Saves(host));
        var ok = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["owner_id"] = 1, ["category_id"] = 1, ["shelf_id"] = 1 }, version));
        var cleared = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["owner_id"] = null }, version));
        Assert.Equal(("succeeded", "succeeded"), (ok.GetProperty("status").GetString(), cleared.GetProperty("status").GetString()));
        var row = (await RowAsync<Item>(host, 1))!;
        Assert.Equal((null, 1, 1), (row.OwnerId, row.CategoryId!.Value, row.ShelfId!.Value));
    }

    [Fact]
    public async Task A_foreign_key_value_needs_the_read_permission_of_its_target()
    {
        await using var host = await StartAsync();
        await StoreHost.AsAdminAsync(host, "adminkit_mcp.use", "entities.items.read", "entities.items.update");
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var refused = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["owner_id"] = 1 }, McpVersion.Encode([5L])!));

        Assert.Equal(AdminMcpErrorCodes.MissingPermission, Code(refused));
        Assert.Null((await RowAsync<Item>(host, 1))!.OwnerId);
    }

    [Fact]
    public async Task The_results_of_the_service_map_to_statuses_duplicate_and_not_found()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await using var mfa = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);
        var version = McpVersion.Encode([5L])!;

        var duplicate = await DataAsync(mfa, EntityWriteTools.CreateName, Create("items", new(Desk()) { ["sku"] = "L-1" }));
        var otherTenant = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "2", new() { ["name"] = "Taken" }, version));
        var unknown = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "999", new() { ["name"] = "Taken" }, version, confirm: false));

        Assert.Equal("duplicate", duplicate.GetProperty("status").GetString());
        Assert.Equal("not_found", otherTenant.GetProperty("status").GetString());
        Assert.Equal("not_found", unknown.GetProperty("status").GetString());
        Assert.Equal("Other tenant item", (await RowAsync<Item>(host, 2))!.Name);
    }

    [Fact]
    public async Task A_repeated_property_keeps_its_last_value_which_is_the_value_that_is_checked_and_written()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        using var changes = JsonDocument.Parse("""{ "name": "bad", "name": "Good" }""");
        var args = Update("items", "1", [], McpVersion.Encode([5L])!);
        args["changes"] = changes.RootElement;

        var data = await DataAsync(client, EntityWriteTools.UpdateName, args);

        Assert.Equal("succeeded", data.GetProperty("status").GetString());
        Assert.Equal("Good", (await RowAsync<Item>(host, 1))!.Name);
    }

    [Fact]
    public async Task A_field_that_the_base_scope_reads_for_this_call_is_refused()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var version = McpVersion.Encode([4L])!;

        var region = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("scoped", "1", new() { ["region"] = "us" }, version));
        var zone = await DataAsync(client, EntityWriteTools.UpdateName, Update("scoped", "1", new() { ["zone"] = "a" }, version, confirm: false));
        ScopeSwitch.UseZone = true;
        JsonElement zoneLater;
        try
        {
            // The scope of this call reads another member than at start: the start view alone is not enough.
            zoneLater = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("scoped", "1", new() { ["zone"] = "b" }, version));
        }
        finally
        {
            ScopeSwitch.UseZone = false;
        }

        Assert.Equal("changes.region", Argument(region));
        Assert.Equal("preview", zone.GetProperty("status").GetString());
        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "changes.zone"), (Code(zoneLater), Argument(zoneLater)));
        Assert.Equal("a", (await RowAsync<Scoped>(host, 1))!.Zone);
    }

    [Fact]
    public async Task A_preview_never_calls_the_handler_and_a_handler_message_is_never_copied()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var calls = host.Services.GetRequiredService<HandlerCalls>();
        var version = await VersionAsync(client, "handled", "1");

        var createPreview = await DataAsync(client, EntityWriteTools.CreateName, Create("handled", new() { ["name"] = "n" }, confirm: false));
        var updatePreview = await DataAsync(client, EntityWriteTools.UpdateName, Update("handled", "1", new() { ["name"] = "n" }, version, confirm: false));
        var missing = await DataAsync(client, EntityWriteTools.UpdateName, Update("handled", "99", new() { ["name"] = "n" }, version, confirm: false));
        Assert.Equal(0, calls.Count);
        var create = await DataAsync(client, EntityWriteTools.CreateName, Create("handled", new() { ["name"] = "n" }));
        calls.Next = AdminEntityResult.Conflict(HandledHandler.ConflictMarker);
        var (_, conflict) = await CallAsync(client, EntityWriteTools.UpdateName, Update("handled", "1", new() { ["name"] = "n" }, version));
        calls.Next = AdminEntityResult.Rejected(HandledHandler.ConflictMarker);
        var (_, rejected) = await CallAsync(client, EntityWriteTools.UpdateName, Update("handled", "1", new() { ["name"] = "n" }, version));

        Assert.Equal(("preview", "preview", "not_found"), (createPreview.GetProperty("status").GetString(), updatePreview.GetProperty("status").GetString(), missing.GetProperty("status").GetString()));
        Assert.Equal("succeeded", create.GetProperty("status").GetString());
        Assert.Equal("conflict", conflict.GetProperty("data").GetProperty("status").GetString());
        Assert.DoesNotContain(HandledHandler.ConflictMarker, conflict.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("rejected", rejected.GetProperty("data").GetProperty("status").GetString());
        Assert.DoesNotContain(HandledHandler.ConflictMarker, rejected.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(3, calls.Count);
    }

    [Fact]
    public async Task A_delete_takes_one_id_a_restrict_dependent_is_in_use_and_the_preview_deletes_nothing()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        const string delete = "entities.parents.delete";
        var saves = Saves(host);

        var two = await ErrorAsync(client, EntityWriteTools.ActionName, Action("parents", delete, ["1", "2"]));
        var preview = await DataAsync(client, EntityWriteTools.ActionName, Action("parents", delete, ["2"], confirm: false));
        Assert.Equal(saves, Saves(host));
        Assert.NotNull(await RowAsync<Parent>(host, 2));
        var inUse = await DataAsync(client, EntityWriteTools.ActionName, Action("parents", delete, ["1"]));
        var deleted = await DataAsync(client, EntityWriteTools.ActionName, Action("parents", delete, ["2"]));
        var gone = await DataAsync(client, EntityWriteTools.ActionName, Action("parents", delete, ["2"]));

        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "ids"), (Code(two), Argument(two)));
        Assert.Equal("preview", preview.GetProperty("runs")[0].GetProperty("status").GetString());
        Assert.Equal(("in_use", "failed", "in_use"), (inUse.GetProperty("status").GetString(), inUse.GetProperty("runs")[0].GetProperty("status").GetString(), inUse.GetProperty("runs")[0].GetProperty("code").GetString()));
        Assert.Equal("succeeded", deleted.GetProperty("status").GetString());
        Assert.Equal("not_found", gone.GetProperty("status").GetString());
        Assert.Null(await RowAsync<Parent>(host, 2));
        Assert.NotNull(await RowAsync<Parent>(host, 1));
        var service = (await AuditAsync(host, delete)).Single(e => e.Outcome == "succeeded");
        Assert.Equal(("mcp", "agent change"), (service.Via, service.Reason));
    }

    [Fact]
    public async Task A_dependent_that_the_base_scope_includes_is_in_use_and_keeps_its_foreign_key()
    {
        await using var host = await StartAsync(
            mcp: m => m.Entity("anchors", e => e.AllowActions("entities.anchors.delete")).Entity("parents_included", e => e.AllowActions("entities.parents_included.delete")),
            admin: AddDeleteBehaviors);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var anchor = await DataAsync(client, EntityWriteTools.ActionName, Action("anchors", "entities.anchors.delete", ["1"]));
        var parent = await DataAsync(client, EntityWriteTools.ActionName, Action("parents_included", "entities.parents_included.delete", ["1"]));

        Assert.Equal(("in_use", "in_use"), (anchor.GetProperty("runs")[0].GetProperty("code").GetString(), parent.GetProperty("runs")[0].GetProperty("code").GetString()));
        Assert.NotNull(await RowAsync<Anchor>(host, 1));
        Assert.Equal(1, (await RowAsync<Chain>(host, 1))!.AnchorId);
        Assert.NotNull(await RowAsync<Parent>(host, 1));
        Assert.Equal(1, (await RowAsync<Child>(host, 1))!.ParentId);
    }

    [Fact]
    public async Task A_trusted_handler_with_a_scope_that_MCP_cannot_read_gets_its_writable_field_and_runs_the_update()
    {
        static void Host(AdminKitBuilder k) => k.AddEntity<WriteDb, Handled>("handled_scoped", e =>
        {
            e.DisplayName = "Handled scoped";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(h => h.Name);
            e.Field(h => h.Name);
            e.UseHandler<HandledHandler>();

            // The whole row as a value: the collector cannot read it, EF translates it.
            e.Query(q => q.Where(h => h != null));
        });

        await using var host = await StartAsync(mcp: m => m.Entity("handled_scoped", e => e.AllowUpdate().TrustHandler()), admin: Host);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var calls = host.Services.GetRequiredService<HandlerCalls>();
        var version = await VersionAsync(client, "handled_scoped", "1");

        var update = await DataAsync(client, EntityWriteTools.UpdateName, Update("handled_scoped", "1", new() { ["name"] = "n" }, version));

        Assert.True(View(host, "handled_scoped").Writes.OnUpdate.Contains("name"));
        Assert.Equal("succeeded", update.GetProperty("status").GetString());
        Assert.Equal(1, calls.Count);
    }

    [Fact]
    public async Task A_trusted_handler_whose_scope_now_gives_the_whole_row_to_host_code_refuses_the_update_as_an_invalid_argument()
    {
        // The scope reads only a member at start; for this call it gives the whole row to a host method.
        var whole = false;
        void Host(AdminKitBuilder k) => k.AddEntity<WriteDb, Handled>("handled_switch", e =>
        {
            e.DisplayName = "Handled switch";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(h => h.Name);
            e.Field(h => h.Name);
            e.UseHandler<HandledHandler>();
            e.Query(q => whole ? q.Where(h => WriteRules.AllowedHandled(h)) : q.Where(h => h.Id > 0));
        });

        await using var host = await StartAsync(mcp: m => m.Entity("handled_switch", e => e.AllowUpdate().TrustHandler()), admin: Host);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var calls = host.Services.GetRequiredService<HandlerCalls>();
        var version = await VersionAsync(client, "handled_switch", "1");
        Assert.Contains("name", View(host, "handled_switch").Writes.OnUpdate);

        whole = true;
        var error = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("handled_switch", "1", new() { ["name"] = "n" }, version));

        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Code(error));
        Assert.Equal("changes.name", Argument(error));
        Assert.Equal(0, calls.Count);
        Assert.Equal("h", (await RowAsync<Handled>(host, 1))!.Name);
    }

    [Fact]
    public async Task A_restore_previews_and_restores_a_deleted_row_and_a_row_that_is_not_deleted_is_not_found()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        const string restore = "entities.bins.restore";

        var preview = await DataAsync(client, EntityWriteTools.ActionName, Action("bins", restore, ["2"], confirm: false));
        var notDeleted = await DataAsync(client, EntityWriteTools.ActionName, Action("bins", restore, ["1"], confirm: false));
        Assert.NotNull((await RowAsync<Bin>(host, 2))!.DeletedAt);
        var two = await ErrorAsync(client, EntityWriteTools.ActionName, Action("bins", restore, ["1", "2"]));
        var restored = await DataAsync(client, EntityWriteTools.ActionName, Action("bins", restore, ["2"]));

        Assert.Equal("preview", preview.GetProperty("runs")[0].GetProperty("status").GetString());
        Assert.Equal("not_found", notDeleted.GetProperty("runs")[0].GetProperty("status").GetString());
        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "ids"), (Code(two), Argument(two)));
        Assert.Equal("succeeded", restored.GetProperty("status").GetString());
        Assert.Null((await RowAsync<Bin>(host, 2))!.DeletedAt);
    }

    [Fact]
    public async Task A_restore_with_only_the_read_permission_is_refused_before_any_row_is_read()
    {
        await using var host = await StartAsync();
        await StoreHost.AsAdminAsync(host, "adminkit_mcp.use", "entities.bins.read", "entities.parents.read", "entities.parents.delete");
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var preview = await ErrorAsync(client, EntityWriteTools.ActionName, Action("bins", "entities.bins.restore", ["2"], confirm: false));
        var commit = await ErrorAsync(client, EntityWriteTools.ActionName, Action("bins", "entities.bins.restore", ["2"]));

        Assert.Equal(AdminMcpErrorCodes.MissingPermission, Code(preview));
        Assert.Equal(AdminMcpErrorCodes.MissingPermission, Code(commit));
        Assert.NotNull((await RowAsync<Bin>(host, 2))!.DeletedAt);
    }

    [Fact]
    public async Task Host_actions_run_by_their_scope_and_a_failure_message_is_never_copied()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var touches = Volatile.Read(ref Touches);

        var rowTwo = await ErrorAsync(client, EntityWriteTools.ActionName, Action("items", FlagAction, ["1", "2"]));
        var (_, flag) = await CallAsync(client, EntityWriteTools.ActionName, Action("items", FlagAction, ["1"]));
        var preview = await DataAsync(client, EntityWriteTools.ActionName, Action("items", TouchAction, ["1", "2"], confirm: false));
        Assert.Equal(touches, Volatile.Read(ref Touches));
        var bulk = await DataAsync(client, EntityWriteTools.ActionName, Action("items", TouchAction, ["1", "2"]));
        var tooMany = await ErrorAsync(client, EntityWriteTools.ActionName, Action("items", TouchAction, [.. Enumerable.Range(1, 21).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))]));
        var repeated = await ErrorAsync(client, EntityWriteTools.ActionName, Action("items", TouchAction, ["1", "1"]));

        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "ids"), (Code(rowTwo), Argument(rowTwo)));
        Assert.Equal("rejected", flag.GetProperty("data").GetProperty("status").GetString());
        Assert.Equal(("failed", JsonValueKind.Null), (flag.GetProperty("data").GetProperty("runs")[0].GetProperty("status").GetString(), flag.GetProperty("data").GetProperty("runs")[0].GetProperty("code").ValueKind));
        Assert.DoesNotContain(ActionMarker, flag.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", flag.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(["preview", "not_found"], preview.GetProperty("runs").EnumerateArray().Select(r => r.GetProperty("status").GetString()));
        Assert.Equal(["succeeded", "failed"], bulk.GetProperty("runs").EnumerateArray().Select(r => r.GetProperty("status").GetString()));
        Assert.Equal("not_found", bulk.GetProperty("runs")[1].GetProperty("code").GetString());
        Assert.Equal(touches + 1, Volatile.Read(ref Touches));
        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "ids"), (Code(tooMany), Argument(tooMany)));
        Assert.Equal((AdminMcpErrorCodes.InvalidArgument, "ids[1]"), (Code(repeated), Argument(repeated)));
    }

    [Fact]
    public async Task Describe_shows_only_the_MCP_writable_fields_and_the_foreign_key_targets()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);

        var fields = (await DataAsync(client, "describe_entity", new() { ["entity"] = "items" })).GetProperty("fields").EnumerateArray()
            .ToDictionary(f => f.GetProperty("key").GetString()!, f => f);

        string[] writable = ["name", "sku", "count", "code", "price", "kind", "at", "owner_id", "category_id", "shelf_id", "address_city"];
        string[] refused = ["secret", "tenant_id", "hidden_id", "lot_a", "category_code", "shout", "label", "version"];
        Assert.All(writable, k => Assert.True(fields[k].GetProperty("writable_on_create").GetBoolean(), k));
        Assert.All(refused, k => Assert.False(fields[k].GetProperty("writable_on_create").GetBoolean(), k));
        Assert.All(refused, k => Assert.False(fields[k].GetProperty("writable_on_update").GetBoolean(), k));
        Assert.Equal("owners", fields["owner_id"].GetProperty("target_entity").GetString());
        Assert.Equal("shelves", fields["shelf_id"].GetProperty("target_entity").GetString());
    }

    [Fact]
    public async Task Describe_shows_the_allowed_values_of_a_select_field_and_get_row_returns_the_raw_value()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var fields = (await DataAsync(client, "describe_entity", new() { ["entity"] = "items" })).GetProperty("fields").EnumerateArray()
            .ToDictionary(f => f.GetProperty("key").GetString()!, f => f);
        var row = await DataAsync(client, "get_row", new() { ["entity"] = "items", ["id"] = "1" });

        Assert.Equal(["L-1", "L-2"], fields["sku"].GetProperty("choices").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal([("L-1", "Lamp SKU"), ("L-2", "Second SKU")], fields["sku"].GetProperty("options").EnumerateArray().Select(o => (o.GetProperty("value").GetString(), o.GetProperty("label").GetString())));
        Assert.Equal(["Plain"], fields["kind"].GetProperty("choices").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(JsonValueKind.Null, fields["name"].GetProperty("options").ValueKind);
        Assert.Equal("L-1", row.GetProperty("values").GetProperty("sku").GetString());
        Assert.Equal("Plain", row.GetProperty("values").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Describe_runs_a_shared_option_source_once_and_a_failing_source_leaves_only_its_member_without_options()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var source = host.Services.GetRequiredService<SkuSource>();

        var describe = await DataAsync(client, "describe_entity", new() { ["entity"] = "items" });
        var once = source.Calls;
        source.Fail = true;
        var failed = await DataAsync(client, "describe_entity", new() { ["entity"] = "items" });

        // The column and the field "sku" share one select: one call for each describe_entity.
        Assert.Equal(1, once);
        Assert.Equal(2, source.Calls);
        var column = describe.GetProperty("columns").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "sku");
        Assert.Equal(["L-1", "L-2"], column.GetProperty("choices").EnumerateArray().Select(c => c.GetString()));
        var fields = failed.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("key").GetString()!, f => f);
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (fields["sku"].GetProperty("choices").ValueKind, fields["sku"].GetProperty("options").ValueKind));
        Assert.Equal(["Plain"], fields["kind"].GetProperty("choices").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("columns").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "sku").GetProperty("choices").ValueKind);
    }

    [Fact]
    public async Task A_value_that_is_not_an_option_is_invalid_in_the_preview_and_the_commit_and_null_is_the_none_option()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var version = await VersionAsync(client, "items", "1");
        var saves = Saves(host);
        var bad = new Dictionary<string, object?> { ["sku"] = "L-9", ["kind"] = "Fragile" };

        var preview = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", bad, version, confirm: false));
        var commit = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", bad, version));
        Assert.Equal(saves, Saves(host));
        var good = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["sku"] = "L-2" }, version));
        var none = await DataAsync(client, EntityWriteTools.UpdateName, Update("items", "1", new() { ["sku"] = null }, await VersionAsync(client, "items", "1")));

        Assert.Equal(("invalid", "not_an_option", "not_an_option"), (commit.GetProperty("status").GetString(), commit.GetProperty("errors").GetProperty("sku").GetString(), commit.GetProperty("errors").GetProperty("kind").GetString()));
        Assert.Equal(commit.GetProperty("errors").GetRawText(), preview.GetProperty("errors").GetRawText());
        Assert.Equal(("succeeded", "succeeded"), (good.GetProperty("status").GetString(), none.GetProperty("status").GetString()));
        var item = (await RowAsync<Item>(host, 1))!;
        Assert.Equal((null, ItemKind.Plain), (item.Sku, item.Kind));
    }

    [Fact]
    public async Task The_descriptions_say_that_confirm_is_no_approval_and_that_a_create_is_not_repeated_after_service_error()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var tools = (await client.ListToolsAsync()).Where(t => WriteTools.Contains(t.Name)).ToDictionary(t => t.Name, t => t.Description);

        Assert.All(tools.Values, d => Assert.Contains("confirm is not an approval by a person", d, StringComparison.Ordinal));
        Assert.All(tools.Values, d => Assert.Contains("counts against the write limit", d, StringComparison.Ordinal));
        Assert.Contains("after service_error, do not call create_row again", tools[EntityWriteTools.CreateName], StringComparison.Ordinal);
        Assert.Contains("do not repeat the call", tools[EntityWriteTools.UpdateName], StringComparison.Ordinal);
    }
}
