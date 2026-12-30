using System.Net;
using System.Text;
using System.Text.Json;
using AdminKit.Audit;
using AdminKit.Mcp.Pipeline;

namespace AdminKit.Mcp.Tests.Pipeline;

/// <summary>The aggregate buckets and the stored shape of every MCP <c>after</c> (through the real redactor).</summary>
public sealed class AuditBufferTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly AdminActor Admin = new("a1", "Ada", AdminActorKind.Admin);

    public static TheoryData<object, string[]> Afters() => new()
    {
        { new McpReadAfter(Guid.NewGuid(), "search_rows", "products", 2, 3, ["1", "2"], false), ["tid", "tool", "entity", "calls", "rows", "row_ids", "ids_truncated"] },
        { new McpDeniedAfter(Guid.NewGuid(), "rate_limited", 4, 1), ["tid", "reason", "http_429", "tool_errors"] },
        { new McpLostAfter(7, 2), ["calls", "buckets"] },
        { new McpCallAfter(Guid.NewGuid(), "list_audit", null, [1, 2]), ["tid", "tool", "entity", "entry_ids"] },
        { new McpCallAfter(Guid.NewGuid(), "get_row", "products"), ["tid", "tool", "entity"] },
    };

    [Theory]
    [MemberData(nameof(Afters))]
    public void Every_after_type_keeps_its_snake_case_keys_and_no_value_is_redacted(object after, string[] keys)
    {
        var json = AdminAuditRedactor.ToJson(after, out var error);

        Assert.Null(error);
        using var document = JsonDocument.Parse(json!);
        Assert.Equal(keys, document.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain(AdminAuditRedactor.Redacted, json, StringComparison.Ordinal);
        Assert.DoesNotContain("_truncated\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Five_hundred_GUIDs_are_cut_to_fit_12_KB_with_ids_truncated()
    {
        var ids = Enumerable.Range(0, 500).Select(_ => Guid.NewGuid().ToString()).ToList();
        var token = Guid.NewGuid();

        var after = McpAuditBuffer.ReadAfter(token, "search_rows", "products", 25, 500, ids, truncated: false);
        var json = AdminAuditRedactor.ToJson(after, out _)!;

        Assert.True(after.IdsTruncated);
        Assert.InRange(Encoding.UTF8.GetByteCount(json), 11 * 1024, McpAuditBuffer.MaxAfterBytes);
        Assert.Equal(ids.Take(after.RowIds.Count), after.RowIds);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(token.ToString(), document.RootElement.GetProperty("tid").GetString());
        Assert.True(document.RootElement.GetProperty("ids_truncated").GetBoolean());
        Assert.False(document.RootElement.TryGetProperty("_truncated", out _));
    }

    [Fact]
    public void Escaped_ids_count_in_the_cut_and_a_small_list_is_not_cut()
    {
        // Each non-ASCII character is stored as \uXXXX (6 bytes), and < > & as escapes too.
        var ids = Enumerable.Range(0, 500).Select(i => new string('ж', 190) + "<&>" + i).ToList();

        var after = McpAuditBuffer.ReadAfter(Guid.NewGuid(), "search_rows", "products", 1, 500, ids, truncated: false);
        var small = McpAuditBuffer.ReadAfter(Guid.NewGuid(), "search_rows", "products", 1, 2, ["a", "b"], truncated: false);

        Assert.True(McpAuditBuffer.Bytes(after) <= McpAuditBuffer.MaxAfterBytes);
        Assert.InRange(after.RowIds.Count, 1, 20);
        Assert.False(small.IdsTruncated);
        Assert.Equal(["a", "b"], small.RowIds);
    }

    [Fact]
    public void A_long_id_is_cut_to_200_characters_never_inside_a_surrogate_pair()
    {
        var pair = "\U0001F600";
        var split = new string('a', 199) + pair + "tail";
        var plain = new string('b', 250);

        Assert.Equal(199, McpAuditBuffer.Cut(split).Length);
        Assert.False(char.IsHighSurrogate(McpAuditBuffer.Cut(split)[^1]));
        Assert.Equal(200, McpAuditBuffer.Cut(plain).Length);
        Assert.Equal("short", McpAuditBuffer.Cut("short"));
    }

    [Fact]
    public void One_minute_merges_calls_and_distinct_ids_and_caps_at_500()
    {
        var time = new ManualTime(Start);
        var buffer = new McpAuditBuffer(time);
        var token = Guid.NewGuid();
        buffer.AddRead(token, Admin, IPAddress.Loopback, "c1", "search_rows", "products", ["1", "2"]);
        buffer.AddRead(token, Admin, IPAddress.Loopback, "c2", "search_rows", "products", ["2", "3"]);
        buffer.AddRead(token, Admin, IPAddress.Loopback, "c3", "search_rows", "products", [.. Enumerable.Range(10, 600).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        buffer.AddRead(token, Admin, IPAddress.Loopback, "c4", "search_rows", "notes", ["1"]);
        time.Advance(TimeSpan.FromMinutes(1));
        buffer.AddRead(token, Admin, IPAddress.Loopback, "c5", "search_rows", "products", ["9"]);

        var closed = buffer.TakeClosed(time.Now - TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1));

        Assert.Equal(2, closed.Count);
        var products = closed.Single(b => b.Key.Entity == "products");
        Assert.Equal(3, products.Calls);
        Assert.Equal(604, products.Rows);
        Assert.Equal(500, products.Ids.Count);
        Assert.True(products.IdsTruncated);
        Assert.Equal(["1", "2", "3"], products.Ids.Take(3));
        Assert.Equal("c1", products.CorrelationId);
        Assert.Equal(3, buffer.Count);
    }

    [Fact]
    public void A_late_add_after_the_close_makes_a_new_bucket()
    {
        var time = new ManualTime(Start);
        var buffer = new McpAuditBuffer(time);
        var token = Guid.NewGuid();
        buffer.AddDenied(token, Admin, null, "c1", http429: true);

        var first = buffer.TakeClosed(DateTimeOffset.MaxValue);
        buffer.AddDenied(token, Admin, null, "c2", http429: false);
        var second = buffer.TakeClosed(DateTimeOffset.MaxValue);

        var bucket = Assert.Single(first);
        Assert.Equal(2, second.Count);
        Assert.Equal(1, bucket.Http429);
        Assert.Equal(1, second.Single(b => !ReferenceEquals(b, bucket)).ToolErrors);
    }

    [Fact]
    public void The_read_gate_opens_60_s_after_the_end_of_an_unwritten_minute()
    {
        var time = new ManualTime(Start + TimeSpan.FromSeconds(30));
        var buffer = new McpAuditBuffer(time);
        buffer.AddRead(Guid.NewGuid(), Admin, null, "c", "t", null, []);

        time.Advance(TimeSpan.FromSeconds(90));
        Assert.False(buffer.Overdue);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(buffer.Overdue);

        var bucket = Assert.Single(buffer.TakeClosed(DateTimeOffset.MaxValue));
        Assert.True(buffer.Overdue);
        buffer.Written(bucket);
        Assert.False(buffer.Overdue);
    }
}
