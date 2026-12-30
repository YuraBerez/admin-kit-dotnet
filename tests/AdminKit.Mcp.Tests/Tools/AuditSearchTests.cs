using System.Text.Json;
using AdminKit.Audit;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tests.Pipeline;
using AdminKit.Mcp.Tools;
using ModelContextProtocol;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>The arguments, the time window and the cursor of <c>search_audit</c>.</summary>
public sealed class AuditSearchTests
{
    private static readonly DateTimeOffset Now = AuditWorld.Start;

    private static string Code(JsonElement json) => TestTools.Code(json) ?? "none";

    private static async Task<JsonElement> InvalidAsync(AuditWorld world, Dictionary<string, object?> args)
    {
        var (result, json) = await world.SearchAsync(args);
        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Code(json));
        return json;
    }

    [Fact]
    public async Task Newest_first_with_the_item_fields_and_no_ip_before_or_after()
    {
        await using var world = await AuditWorld.StartAsync();
        var old = await world.SeedAsync(Now.AddHours(-2));
        var recent = await world.SeedAsync(Now.AddHours(-1), r =>
        {
            r.Ip = System.Net.IPAddress.Parse("203.0.113.9");
            r.Before = """{"a":1}""";
            r.After = """{"a":2}""";
            r.Via = "mcp";
        });

        var (result, json) = await world.SearchAsync();

        Assert.False(result.IsError ?? false);
        Assert.Equal([recent, old], AuditWorld.Ids(json));
        var item = json.GetProperty("data").GetProperty("items")[0];
        Assert.Equal(
            ["id", "occurred_at", "actor_kind", "actor_id", "actor_name", "action", "target_type", "target_id", "state", "via"],
            item.EnumerateObject().Select(p => p.Name));
        Assert.Equal("2026-12-30T09:00:30Z", item.GetProperty("occurred_at").GetString());
        Assert.Equal("mcp", item.GetProperty("via").GetString());
        Assert.DoesNotContain("203.0.113.9", json.GetRawText(), StringComparison.Ordinal);
        Assert.False(json.GetProperty("data").GetProperty("truncated").GetBoolean());
        Assert.Equal(AdminMcpResult.Notice, json.GetProperty("notice").GetString());
        Assert.Null(AuditWorld.Next(json));
    }

    [Fact]
    public async Task From_is_inclusive_and_to_is_exclusive_with_an_entry_exactly_at_to_and_offsets_are_normalised()
    {
        await using var world = await AuditWorld.StartAsync();
        var a = await world.SeedAsync(Now.AddHours(-3));
        var b = await world.SeedAsync(Now.AddHours(-2));
        var c = await world.SeedAsync(Now.AddHours(-1));

        var (_, both) = await world.SearchAsync(new() { ["from"] = AuditWorld.Iso(Now.AddHours(-3)), ["to"] = AuditWorld.Iso(Now.AddHours(-1)) });
        var offset = Now.AddHours(-2).ToOffset(TimeSpan.FromHours(3)).ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
        var (_, fromOffset) = await world.SearchAsync(new() { ["from"] = offset });

        Assert.Equal([b, a], AuditWorld.Ids(both));
        Assert.Equal([c, b], AuditWorld.Ids(fromOffset));
    }

    [Theory]
    [InlineData("2026-12-29T10:00:00")]
    [InlineData("2026-12-29")]
    [InlineData("yesterday")]
    [InlineData("")]
    public async Task A_time_without_an_offset_or_in_another_shape_is_invalid_argument(string value)
    {
        await using var world = await AuditWorld.StartAsync();

        var json = await InvalidAsync(world, new() { ["from"] = value });
        await InvalidAsync(world, new() { ["to"] = value });

        if (value.Length > 4)
        {
            Assert.DoesNotContain(value, json.GetRawText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Every_filter_matches_exactly_and_two_filters_are_ANDed()
    {
        await using var world = await AuditWorld.StartAsync();
        var matching = await world.SeedAsync(Now.AddHours(-1), r =>
        {
            r.ActorKind = "system";
            r.ActorId = "actor-x";
            r.Action = "seed.other";
            r.TargetType = "thing";
            r.TargetId = "77";
            r.Outcome = "failed";
            r.CorrelationId = "corr-x";
        });
        var plain = await world.SeedAsync(Now.AddHours(-2));

        async Task<List<long>> By(string key, string value) => AuditWorld.Ids((await world.SearchAsync(new() { [key] = value })).Json);

        Assert.Equal([matching], await By("actor_kind", "system"));
        Assert.Equal([plain], await By("actor_kind", "admin"));
        Assert.Empty(await By("actor_kind", "anonymous"));
        Assert.Equal([matching], await By("actor_id", "actor-x"));
        Assert.Equal([matching], await By("action", "seed.other"));
        Assert.Equal([matching], await By("target_type", "thing"));
        Assert.Equal([matching], await By("target_id", "77"));
        Assert.Equal([matching], await By("outcome", "failed"));
        Assert.Equal([plain], await By("outcome", "succeeded"));
        Assert.Equal([matching], await By("correlation_id", "corr-x"));
        Assert.Empty(await By("action", "seed"));
        Assert.Equal([matching], AuditWorld.Ids((await world.SearchAsync(new() { ["actor_kind"] = "system", ["target_id"] = "77" })).Json));
        Assert.Empty(AuditWorld.Ids((await world.SearchAsync(new() { ["actor_kind"] = "admin", ["target_id"] = "77" })).Json));
    }

    [Fact]
    public async Task The_attempted_and_unknown_outcomes_filter_attempts_by_result_and_age()
    {
        await using var world = await AuditWorld.StartAsync();
        var attempt = await world.SeedAsync(Now.AddHours(-2), r => r.Outcome = "attempted");
        await world.SeedAsync(Now.AddHours(-1), r =>
        {
            r.Outcome = "succeeded";
            r.AttemptId = attempt;
        });
        var lost = await world.SeedAsync(Now.AddHours(-3), r => r.Outcome = "attempted");

        var (_, attempted) = await world.SearchAsync(new() { ["outcome"] = "attempted" });
        var (_, unknown) = await world.SearchAsync(new() { ["outcome"] = "unknown" });

        Assert.Equal([attempt, lost], AuditWorld.Ids(attempted));
        Assert.Equal([lost], AuditWorld.Ids(unknown));
        Assert.Equal("unknown", unknown.GetProperty("data").GetProperty("items")[0].GetProperty("state").GetString());
    }

    [Fact]
    public async Task The_via_filter_finds_MCP_entries_and_the_call_entries_but_not_a_UI_entry()
    {
        await using var world = await AuditWorld.StartAsync();
        var mcp = await world.SeedAsync(Now.AddHours(-1), r => r.Via = "mcp");
        var ui = await world.SeedAsync(Now.AddHours(-2));
        await world.SearchAsync();

        var (_, found) = await world.SearchAsync(new() { ["via"] = "mcp" }, seedOnly: false);

        var ids = AuditWorld.Ids(found);
        Assert.Contains(mcp, ids);
        Assert.DoesNotContain(ui, ids);
        Assert.Contains(found.GetProperty("data").GetProperty("items").EnumerateArray(), i => i.GetProperty("action").GetString() == McpAuditActions.ToolCall);
    }

    // ---- Window matrix ----

    [Fact]
    public async Task With_no_range_the_window_is_the_last_7_days_and_from_reaches_further_back()
    {
        await using var world = await AuditWorld.StartAsync();
        var inside = await world.SeedAsync(Now.AddDays(-6));
        var outside = await world.SeedAsync(Now.AddDays(-8));

        var (_, byDefault) = await world.SearchAsync();
        var (_, withFrom) = await world.SearchAsync(new() { ["from"] = AuditWorld.Iso(Now.AddDays(-9)) });
        var (_, byCorrelation) = await world.SearchAsync(new() { ["correlation_id"] = "corr-1" });

        Assert.Equal([inside], AuditWorld.Ids(byDefault));
        Assert.Equal([inside, outside], AuditWorld.Ids(withFrom));
        Assert.Equal([inside], AuditWorld.Ids(byCorrelation));
    }

    [Fact]
    public async Task With_only_to_the_window_starts_7_days_before_it()
    {
        await using var world = await AuditWorld.StartAsync();
        var to = Now.AddDays(-20);
        var inside = await world.SeedAsync(to.AddDays(-6));
        await world.SeedAsync(to.AddDays(-8));

        var (_, json) = await world.SearchAsync(new() { ["to"] = AuditWorld.Iso(to) });

        Assert.Equal([inside], AuditWorld.Ids(json));
    }

    [Fact]
    public async Task With_only_from_the_window_is_open_and_from_may_be_31_days_old_but_not_one_tick_older()
    {
        await using var world = await AuditWorld.StartAsync();
        var id = await world.SeedAsync(Now.AddDays(-30));

        var (ok, json) = await world.SearchAsync(new() { ["from"] = AuditWorld.IsoTicks(Now.AddDays(-31)) });
        await InvalidAsync(world, new() { ["from"] = AuditWorld.IsoTicks(Now.AddDays(-31).AddTicks(-1)) });
        var (future, futureJson) = await world.SearchAsync(new() { ["from"] = AuditWorld.Iso(Now.AddDays(2)) });

        Assert.False(ok.IsError ?? false);
        Assert.Equal([id], AuditWorld.Ids(json));
        Assert.False(future.IsError ?? false);
        Assert.Empty(AuditWorld.Ids(futureJson));
    }

    [Fact]
    public async Task With_both_ends_the_span_may_be_exactly_31_days_and_to_must_be_after_from()
    {
        await using var world = await AuditWorld.StartAsync();
        var from = Now.AddDays(-40);

        var (ok, _) = await world.SearchAsync(new() { ["from"] = AuditWorld.IsoTicks(from), ["to"] = AuditWorld.IsoTicks(from.AddDays(31)) });
        await InvalidAsync(world, new() { ["from"] = AuditWorld.IsoTicks(from), ["to"] = AuditWorld.IsoTicks(from.AddDays(31).AddTicks(1)) });
        await InvalidAsync(world, new() { ["from"] = AuditWorld.Iso(from), ["to"] = AuditWorld.Iso(from) });
        await InvalidAsync(world, new() { ["from"] = AuditWorld.Iso(from), ["to"] = AuditWorld.Iso(from.AddSeconds(-1)) });

        Assert.False(ok.IsError ?? false);
    }

    // ---- Cursor ----

    [Fact]
    public async Task Three_pages_over_more_than_100_entries_lose_and_repeat_nothing_and_the_cursor_ends_with_null()
    {
        await using var world = await AuditWorld.StartAsync();
        var all = new List<long>();
        for (var i = 0; i < 120; i++)
        {
            // Four entries share each second, so the ID is the tie break.
            all.Add(await world.SeedAsync(Now.AddHours(-1).AddSeconds(-(i / 4))));
        }

        foreach (var size in new[] { 50, 7 })
        {
            var seen = new List<long>();
            string? cursor = null;
            var pages = 0;
            do
            {
                var args = new Dictionary<string, object?> { ["page_size"] = size };
                if (cursor is not null)
                {
                    args["cursor"] = cursor;
                }

                var (result, json) = await world.SearchAsync(args);
                Assert.False(result.IsError ?? false, json.GetRawText());
                seen.AddRange(AuditWorld.Ids(json));
                cursor = AuditWorld.Next(json);
                pages++;
            }
            while (cursor is not null);

            Assert.Equal(size == 50 ? 3 : 18, pages);
            Assert.Equal(120, seen.Count);
            Assert.Equal(120, seen.Distinct().Count());
            Assert.Equal(all.Order(), seen.Order());
        }
    }

    [Fact]
    public async Task A_changed_filter_with_an_old_cursor_is_accepted_the_cursor_holds_the_position_only()
    {
        await using var world = await AuditWorld.StartAsync();
        for (var i = 0; i < 6; i++)
        {
            await world.SeedAsync(Now.AddHours(-1).AddSeconds(-i));
        }

        var other = await world.SeedAsync(Now.AddMinutes(-90), r => r.Action = "seed.other");
        var (_, first) = await world.SearchAsync(new() { ["page_size"] = 3 });

        var (result, json) = await world.SearchAsync(new() { ["cursor"] = AuditWorld.Next(first), ["action"] = "seed.other" });

        Assert.False(result.IsError ?? false);
        Assert.Equal([other], AuditWorld.Ids(json));
    }

    [Fact]
    public async Task The_default_window_does_not_slide_between_pages()
    {
        await using var world = await AuditWorld.StartAsync();
        for (var i = 0; i < 15; i++)
        {
            await world.SeedAsync(Now.AddDays(-6.9).AddSeconds(-i));
        }

        var (_, first) = await world.SearchAsync(new() { ["page_size"] = 10 });
        world.Time.Advance(TimeSpan.FromDays(1));
        var (_, second) = await world.SearchAsync(new() { ["page_size"] = 10, ["cursor"] = AuditWorld.Next(first) });
        var (_, fresh) = await world.SearchAsync();

        Assert.Equal(10, AuditWorld.Ids(first).Count);
        Assert.Equal(5, AuditWorld.Ids(second).Count);
        Assert.Equal(15, AuditWorld.Ids(first).Concat(AuditWorld.Ids(second)).Distinct().Count());
        Assert.Empty(AuditWorld.Ids(fresh));
        Assert.Null(AuditWorld.Next(second));
    }

    [Fact]
    public async Task With_only_to_the_window_of_page_2_is_the_one_of_page_1()
    {
        await using var world = await AuditWorld.StartAsync();
        var to = Now.AddDays(-3);
        for (var i = 0; i < 15; i++)
        {
            await world.SeedAsync(to.AddDays(-6.9).AddSeconds(-i));
        }

        var args = new Dictionary<string, object?> { ["to"] = AuditWorld.Iso(to), ["page_size"] = 10 };
        var (_, first) = await world.SearchAsync(args);
        world.Time.Advance(TimeSpan.FromHours(5));
        var (result, second) = await world.SearchAsync(new() { ["to"] = AuditWorld.Iso(to), ["page_size"] = 10, ["cursor"] = AuditWorld.Next(first) });

        Assert.False(result.IsError ?? false);
        Assert.Equal(5, AuditWorld.Ids(second).Count);
        Assert.Equal(15, AuditWorld.Ids(first).Concat(AuditWorld.Ids(second)).Distinct().Count());
    }

    [Fact]
    public async Task A_different_from_on_a_later_page_is_invalid_argument_and_the_same_from_is_accepted()
    {
        await using var world = await AuditWorld.StartAsync();
        for (var i = 0; i < 4; i++)
        {
            await world.SeedAsync(Now.AddHours(-1).AddSeconds(-i));
        }

        var from = Now.AddDays(-2);
        var (_, first) = await world.SearchAsync(new() { ["from"] = AuditWorld.Iso(from), ["page_size"] = 2 });
        var cursor = AuditWorld.Next(first);

        var (same, _) = await world.SearchAsync(new() { ["from"] = AuditWorld.Iso(from), ["cursor"] = cursor });
        await InvalidAsync(world, new() { ["from"] = AuditWorld.Iso(from.AddSeconds(1)), ["cursor"] = cursor });

        Assert.False(same.IsError ?? false);
    }

    [Fact]
    public async Task A_cursor_from_newer_than_the_position_is_an_empty_page_and_no_error()
    {
        await using var world = await AuditWorld.StartAsync();
        await world.SeedAsync(Now.AddHours(-3));
        var cursor = McpAuditCursor.Encode(Now.AddHours(-1), new AdminAuditCursor(Now.AddHours(-2), 5));

        var (result, json) = await world.SearchAsync(new() { ["cursor"] = cursor });

        Assert.False(result.IsError ?? false);
        Assert.Empty(AuditWorld.Ids(json));
        Assert.Null(AuditWorld.Next(json));
    }

    [Fact]
    public async Task A_cursor_whose_window_breaks_the_rules_is_refused_on_a_later_page()
    {
        await using var world = await AuditWorld.StartAsync();
        var old = McpAuditCursor.Encode(Now.AddDays(-32), new AdminAuditCursor(Now.AddDays(-1), 5));

        await InvalidAsync(world, new() { ["cursor"] = old });
    }

    [Fact]
    public void A_text_that_the_reader_cursor_cannot_parse_gives_null_so_the_tool_tests_for_it()
    {
        Assert.Null(AdminAuditCursor.Parse("abc"));
        Assert.Null(AdminAuditCursor.Parse("1_x"));
        Assert.Null(AdminAuditCursor.Parse(null));
    }

    public static TheoryData<string, string> BadCursors()
    {
        var ticks = Now.UtcTicks;
        var from = Now.AddDays(-1).UtcTicks;
        var valid = McpAuditCursor.Encode(Now.AddDays(-1), new AdminAuditCursor(Now.AddHours(-1), 5));
        return new TheoryData<string, string>
        {
            { "empty", string.Empty },
            { "length 97", "a1." + new string('A', 94) },
            { "wrong prefix", "b1." + valid[3..] },
            { "no prefix", valid[3..] },
            { "bad base64url", "a1.!!!!" },
            { "padding", valid + "=" },
            { "non-ascii", "a1." + System.Buffers.Text.Base64Url.EncodeToString(new byte[] { 0xC3, 0xA9, 0xC3, 0xA9 }) },
            { "two parts", AuditWorld.RawCursor($"{from}_{ticks}") },
            { "four parts", AuditWorld.RawCursor($"{from}_{ticks}_5_6") },
            { "non-digit part", AuditWorld.RawCursor($"{from}_x_5") },
            { "negative id", AuditWorld.RawCursor($"{from}_{ticks}_-5") },
            { "id 0", AuditWorld.RawCursor($"{from}_{ticks}_0") },
            { "position ticks 0", AuditWorld.RawCursor($"{from}_0_5") },
            { "from ticks 0", AuditWorld.RawCursor($"0_{ticks}_5") },
            { "position ticks over max", AuditWorld.RawCursor($"{from}_{DateTimeOffset.MaxValue.UtcTicks + 1}_5") },
            { "from ticks over max", AuditWorld.RawCursor($"{DateTimeOffset.MaxValue.UtcTicks + 1}_{ticks}_5") },
            { "leading zeros", AuditWorld.RawCursor($"0{from}_{ticks}_5") },
            { "plus sign", AuditWorld.RawCursor($"{from}_{ticks}_+5") },
            { "id over long", AuditWorld.RawCursor($"{from}_{ticks}_99999999999999999999") },
        };
    }

    [Theory]
    [MemberData(nameof(BadCursors))]
    public async Task A_bad_cursor_is_invalid_argument_and_no_part_of_it_is_echoed_or_audited(string name, string cursor)
    {
        await using var world = await AuditWorld.StartAsync();

        var (result, json) = await world.SearchAsync(new() { ["cursor"] = cursor });

        Assert.True(result.IsError, name);
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Code(json));
        var texts = json.GetRawText() + string.Concat(result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));
        if (cursor.Length > 6)
        {
            Assert.DoesNotContain(cursor, texts, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("items", texts, StringComparison.Ordinal);
        var entry = Assert.Single(await world.CallEntriesAsync());
        if (cursor.Length > 6)
        {
            Assert.DoesNotContain(cursor, (entry.After ?? string.Empty) + entry.Reason, StringComparison.Ordinal);
        }
    }

    // ---- Bounds and schema ----

    [Fact]
    public async Task The_default_page_size_is_20_and_1_and_50_work()
    {
        await using var world = await AuditWorld.StartAsync();
        for (var i = 0; i < 60; i++)
        {
            await world.SeedAsync(Now.AddMinutes(-i - 1));
        }

        Assert.Equal(20, AuditWorld.Ids((await world.SearchAsync()).Json).Count);
        Assert.Single(AuditWorld.Ids((await world.SearchAsync(new() { ["page_size"] = 1 })).Json));
        Assert.Equal(50, AuditWorld.Ids((await world.SearchAsync(new() { ["page_size"] = 50 })).Json).Count);
    }

    [Theory]
    [InlineData("page_size", 0)]
    [InlineData("page_size", 51)]
    [InlineData("page_size", -1)]
    [InlineData("module", "{129}")]
    [InlineData("actor_id", "{65}")]
    [InlineData("via", "{21}")]
    [InlineData("correlation_id", "{65}")]
    [InlineData("outcome", "pending")]
    [InlineData("actor_kind", "robot")]
    public async Task An_argument_that_breaks_the_schema_is_invalid_argument_with_the_key_and_a_failed_entry(string name, object value)
    {
        await using var world = await AuditWorld.StartAsync();
        await world.SeedAsync(Now.AddHours(-1), r => r.ActorName = "Marker Person");
        if (value is string text && text.StartsWith('{'))
        {
            value = new string('x', int.Parse(text.Trim('{', '}'), System.Globalization.CultureInfo.InvariantCulture));
        }

        var (result, json) = await world.SearchAsync(new() { [name] = value });

        Assert.True(result.IsError);
        var error = json.GetProperty("error");
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, error.GetProperty("code").GetString());
        Assert.Equal(AdminMcpErrorCodes.MessageOf(AdminMcpErrorCodes.InvalidArgument), error.GetProperty("message").GetString());
        Assert.Equal(name, error.GetProperty("argument").GetString());
        var raw = json.GetRawText();
        Assert.DoesNotContain("Marker Person", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 20), raw, StringComparison.Ordinal);
        Assert.DoesNotContain("pending", raw.Replace("\"argument\"", string.Empty), StringComparison.Ordinal);
        var entry = Assert.Single(await world.CallEntriesAsync());
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, entry.Reason);
        Assert.Equal("failed", entry.Outcome.ToString());
    }

    [Fact]
    public async Task An_unknown_argument_name_is_invalid_argument_without_the_name_and_a_failed_entry()
    {
        await using var world = await AuditWorld.StartAsync();

        var (result, json) = await world.SearchAsync(new() { ["unknown_name"] = "x" });

        Assert.True(result.IsError);
        var error = json.GetProperty("error");
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, error.GetProperty("code").GetString());
        Assert.False(error.TryGetProperty("argument", out _));
        Assert.DoesNotContain("unknown_name", json.GetRawText(), StringComparison.Ordinal);
        var entry = Assert.Single(await world.CallEntriesAsync());
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, entry.Reason);
        Assert.Equal("failed", entry.Outcome.ToString());
    }

    [Fact]
    public async Task A_missing_or_unknown_argument_of_get_audit_entry_gives_no_data()
    {
        await using var world = await AuditWorld.StartAsync();

        var (missing, missingJson) = await TestTools.CallAsync(world.Client, "get_audit_entry", []);
        var (extra, extraJson) = await TestTools.CallAsync(world.Client, "get_audit_entry", new() { ["id"] = 1, ["extra"] = 1 });

        Assert.True(missing.IsError);
        Assert.False(missingJson.TryGetProperty("data", out _));
        Assert.True(extra.IsError);
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Code(extraJson));
        Assert.False(extraJson.GetProperty("error").TryGetProperty("argument", out _));
    }

    [Fact]
    public async Task A_bad_cursor_or_time_names_its_key_and_not_its_value()
    {
        await using var world = await AuditWorld.StartAsync();

        var (_, cursor) = await world.SearchAsync(new() { ["cursor"] = "a1.zzz" });
        var (_, time) = await world.SearchAsync(new() { ["to"] = "2026-12-29T10:00:00" });

        Assert.Equal("cursor", cursor.GetProperty("error").GetProperty("argument").GetString());
        Assert.Equal("to", time.GetProperty("error").GetProperty("argument").GetString());
    }

    [Fact]
    public async Task The_published_schema_has_the_limits_the_enums_and_no_ip()
    {
        await using var world = await AuditWorld.StartAsync();
        var tools = await world.Client.ListToolsAsync();
        var search = tools.Single(t => t.Name == "search_audit").ProtocolTool;
        var get = tools.Single(t => t.Name == "get_audit_entry").ProtocolTool;

        var input = search.InputSchema;
        var properties = input.GetProperty("properties");
        Assert.True(input.TryGetProperty("additionalProperties", out var extra), input.GetRawText());
        Assert.False(extra.GetBoolean());
        Assert.Equal(
            ["from", "to", "actor_kind", "actor_id", "module", "action", "target_type", "target_id", "outcome", "via", "correlation_id", "cursor", "page_size"],
            properties.EnumerateObject().Select(p => p.Name));
        Assert.Equal(96, properties.GetProperty("cursor").GetProperty("maxLength").GetInt32());
        Assert.Equal(64, properties.GetProperty("actor_id").GetProperty("maxLength").GetInt32());
        Assert.Equal(128, properties.GetProperty("module").GetProperty("maxLength").GetInt32());
        Assert.Equal(20, properties.GetProperty("via").GetProperty("maxLength").GetInt32());
        Assert.Equal(1, properties.GetProperty("page_size").GetProperty("minimum").GetInt32());
        Assert.Equal(50, properties.GetProperty("page_size").GetProperty("maximum").GetInt32());
        Assert.Equal(["succeeded", "failed", "attempted", "unknown"], properties.GetProperty("outcome").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["admin", "system", "anonymous"], properties.GetProperty("actor_kind").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.False(input.TryGetProperty("required", out var required) && required.GetArrayLength() > 0);
        Assert.False(get.InputSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["id"], get.InputSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));

        foreach (var schema in new[] { search.InputSchema.GetRawText(), search.OutputSchema!.Value.GetRawText(), get.InputSchema.GetRawText(), get.OutputSchema!.Value.GetRawText() })
        {
            Assert.DoesNotContain("\"ip\"", schema, StringComparison.OrdinalIgnoreCase);
        }
    }
}
