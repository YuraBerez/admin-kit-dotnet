using System.Net;
using System.Text.Json.Nodes;
using AdminKit.Audit;

namespace AdminKit.Tests.Audit;

public sealed class AdminAuditQueryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("succeeded", false, 60, "succeeded")]
    [InlineData("failed", false, 60, "failed")]
    [InlineData("attempted", true, 60, "attempted")]
    [InlineData("attempted", false, 4, "pending")]
    [InlineData("attempted", false, 5, "unknown")]
    [InlineData("attempted", false, 600, "unknown")]
    public void An_attempt_without_a_result_is_pending_then_unknown_after_five_minutes(string outcome, bool hasResult, int minutesAgo, string state) =>
        Assert.Equal(state, AdminAuditStates.Of(outcome, hasResult, Now.AddMinutes(-minutesAgo), Now));

    [Fact]
    public void A_cursor_round_trips_through_the_query_string_with_full_precision()
    {
        var cursor = new AdminAuditCursor(new DateTimeOffset(2026, 12, 4, 10, 30, 15, TimeSpan.Zero).AddTicks(1234560), 42);

        Assert.Equal(cursor, AdminAuditCursor.Parse(cursor.Format()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("42")]
    [InlineData("a_1")]
    [InlineData("1_b")]
    [InlineData("-1_2")]
    [InlineData("1_2_3")]
    [InlineData("99999999999999999999_1")]
    public void A_bad_cursor_is_ignored(string? text) => Assert.Null(AdminAuditCursor.Parse(text));

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7", null)]
    [InlineData(" 203.0.113.7 ", "203.0.113.7", null)]
    [InlineData("203.0.113.0/24", "203.0.113.0", 24)]
    [InlineData("2001:db8::1", "2001:db8::1", null)]
    [InlineData("2001:db8::/32", "2001:db8::", 32)]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7", null)]
    [InlineData("::ffff:203.0.113.0/120", "203.0.113.0", 24)]
    public void An_ip_filter_is_an_address_or_a_network(string text, string address, int? prefix)
    {
        var filter = AdminAuditIpFilter.Parse(text);

        Assert.Equal(new AdminAuditIpFilter(IPAddress.Parse(address), prefix), filter);
    }

    [Theory]
    [InlineData("example.com")]
    [InlineData("203.0.113")]
    [InlineData("203.0.113.0/33")]
    [InlineData("10.0.0.1/8")]
    [InlineData("/8")]
    public void A_bad_ip_filter_is_null(string text) => Assert.Null(AdminAuditIpFilter.Parse(text));

    [Fact]
    public void The_changed_keys_are_the_top_level_keys_that_differ()
    {
        var before = JsonNode.Parse("""{"name":"Support","permissions":["a"],"kind":"custom","old":1}""");
        var after = JsonNode.Parse("""{"name":"Support desk","permissions":["a"],"kind":"custom","new":2}""");

        Assert.Equal(["name", "new", "old"], AdminAuditReader.ChangedKeys(before, after));
    }

    [Fact]
    public void Every_key_of_one_side_changed_when_the_other_side_is_missing()
    {
        Assert.Equal(["a", "b"], AdminAuditReader.ChangedKeys(null, JsonNode.Parse("""{"b":1,"a":2}""")));
        Assert.Empty(AdminAuditReader.ChangedKeys(null, null));
        Assert.Empty(AdminAuditReader.ChangedKeys(JsonNode.Parse("[1]"), JsonNode.Parse("[2]")));
    }
}
