using System.Net;
using AdminKit.Audit;
using AdminKit.Auth;
using AdminKit.Data;
using AdminKit.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.Tests.Audit;

public sealed class AdminAuditWriterTests
{
    private static readonly AdminActor Admin = new("8f2c", "Ada", AdminActorKind.Admin);

    // CreateRow validates and redacts only; it opens no connection.
    private readonly AdminAuditWriter _writer = new(null!, null!, NullLogger<AdminAuditWriter>.Instance);

    [Theory]
    [InlineData("auth.sign_in", "auth")]
    [InlineData("admins.invite.create", "admins")]
    [InlineData("auth.recovery_code.used", "auth")]
    [InlineData("a.b.c.d", "a")]
    public void Valid_actions_are_stored_with_their_module(string action, string module)
    {
        var row = _writer.CreateRow(Admin, new AdminAuditEntry(action, "admin", "1"), IPAddress.Loopback, "corr");

        Assert.Equal(action, row.Action);
        Assert.Equal(module, row.Module);
        Assert.Equal("admin", row.ActorKind);
        Assert.Equal("8f2c", row.ActorId);
        Assert.Equal("Ada", row.ActorName);
        Assert.Equal(IPAddress.Loopback, row.Ip);
        Assert.Equal("succeeded", row.Outcome);
        Assert.Equal("corr", row.CorrelationId);
        Assert.Equal(0, row.Id);
    }

    [Fact]
    public void The_via_value_is_stored_and_is_null_by_default()
    {
        var entry = new AdminAuditEntry("orders.refund", "order", "1");

        Assert.Null(_writer.CreateRow(Admin, entry, null, "corr").Via);
        Assert.Equal("mcp", _writer.CreateRow(Admin, entry, null, "corr", "mcp").Via);
    }

    [Theory]
    [InlineData("")]
    [InlineData("012345678901234567890")]
    [InlineData("web")]
    [InlineData("MCP")]
    public void A_via_value_other_than_mcp_is_refused(string via) =>
        Assert.Throws<ArgumentException>(() => _writer.CreateRow(Admin, new AdminAuditEntry("orders.refund", "order", "1"), null, "corr", via));

    [Theory]
    [InlineData("auth")]
    [InlineData("a.b.c.d.e")]
    [InlineData("Auth.sign_in")]
    [InlineData("auth.sign_in.")]
    [InlineData("auth..sign_in")]
    [InlineData("1auth.sign_in")]
    [InlineData("auth.sign-in")]
    [InlineData("auth.sign_in\n")]
    [InlineData("")]
    public void Actions_that_are_not_valid_are_rejected(string action)
    {
        Assert.Throws<ArgumentException>(() => _writer.CreateRow(Admin, new AdminAuditEntry(action, "admin", "1"), null, "corr"));
    }

    [Fact]
    public void An_action_longer_than_100_characters_is_rejected()
    {
        var action = "orders." + new string('a', 94);

        Assert.Throws<ArgumentException>(() => _writer.CreateRow(Admin, new AdminAuditEntry(action, "admin", "1"), null, "corr"));
        Assert.Equal(100, _writer.CreateRow(Admin, new AdminAuditEntry(action[..100], "admin", "1"), null, "corr").Action.Length);
    }

    [Fact]
    public void A_module_longer_than_50_characters_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => _writer.CreateRow(Admin, new AdminAuditEntry(new string('m', 51) + ".x", "admin", "1"), null, "corr"));
    }

    [Fact]
    public void Target_id_longer_than_200_and_an_empty_target_type_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => _writer.CreateRow(Admin, new AdminAuditEntry("orders.refund", "order", new string('1', 201)), null, "corr"));
        Assert.Throws<ArgumentException>(() => _writer.CreateRow(Admin, new AdminAuditEntry("orders.refund", " ", "1"), null, "corr"));
        Assert.Null(_writer.CreateRow(Admin, new AdminAuditEntry("audit.retention", "audit", null), null, "corr").TargetId);
    }

    [Fact]
    public void Reason_is_cut_at_1000_characters_and_long_names_are_cut()
    {
        var row = _writer.CreateRow(new AdminActor("1", new string('n', 300), AdminActorKind.Admin), new AdminAuditEntry("orders.refund", "order", "1", Reason: new string('r', 1500)), null, new string('c', 150));

        Assert.Equal(1000, row.Reason!.Length);
        Assert.EndsWith("…", row.Reason, StringComparison.Ordinal);
        Assert.Equal(200, row.ActorName.Length);
        Assert.Equal(100, row.CorrelationId.Length);
    }

    [Fact]
    public void An_actor_id_longer_than_200_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => _writer.CreateRow(new AdminActor(new string('1', 201), "x", AdminActorKind.Admin), new AdminAuditEntry("orders.refund", "order", "1"), null, "corr"));
    }

    [Theory]
    [InlineData(AdminActorKind.Admin, "admin")]
    [InlineData(AdminActorKind.System, "system")]
    [InlineData(AdminActorKind.Anonymous, "anonymous")]
    public void Actor_kind_is_stored_as_text(AdminActorKind kind, string stored)
    {
        Assert.Equal(stored, _writer.CreateRow(new AdminActor("x", "x", kind), new AdminAuditEntry("orders.refund", "order", "1"), null, "corr").ActorKind);
    }

    [Theory]
    [InlineData(AdminAuditOutcome.Succeeded, "succeeded")]
    [InlineData(AdminAuditOutcome.Failed, "failed")]
    [InlineData(AdminAuditOutcome.Attempted, "attempted")]
    public void Outcome_is_stored_as_text(AdminAuditOutcome outcome, string stored)
    {
        Assert.Equal(stored, _writer.CreateRow(Admin, new AdminAuditEntry("orders.refund", "order", "1") { Outcome = outcome }, null, "corr").Outcome);
    }

    [Fact]
    public void Before_and_after_are_redacted_json()
    {
        var row = _writer.CreateRow(Admin, new AdminAuditEntry("orders.refund", "order", "1", new { Password = "p" }, new { Status = "ok" }), null, "corr");

        Assert.Equal("{\"Password\":\"***\"}", row.Before);
        Assert.Equal("{\"Status\":\"ok\"}", row.After);
    }

    [Fact]
    public async Task The_public_log_rejects_an_attempted_entry()
    {
        var log = new AdminAuditLog(new AdminContext(new AdminAuthenticationState()), new AdminContext(new AdminAuthenticationState()), _writer, null!, NullLogger<AdminAuditLog>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(() => log.WriteAsync(new AdminAuditEntry("orders.refund", "order", "1") { Outcome = AdminAuditOutcome.Attempted }));
    }

    [Theory]
    [InlineData(AdminAuthAuditEntry.Succeeded, AdminAuditOutcome.Succeeded)]
    [InlineData(AdminAuthAuditEntry.Failed, AdminAuditOutcome.Failed)]
    public void Auth_hook_maps_the_outcome(string outcome, AdminAuditOutcome expected)
    {
        Assert.Equal(expected, AdminAuthAuditHook.OutcomeOf(outcome));
        Assert.Throws<ArgumentException>(() => AdminAuthAuditHook.OutcomeOf("attempted"));
    }

    [Fact]
    public void The_entry_defaults_to_succeeded()
    {
        Assert.Equal(AdminAuditOutcome.Succeeded, new AdminAuditEntry("orders.refund", "order", "1").Outcome);
    }

    [Theory]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    public void An_IPv4_mapped_client_address_is_stored_as_IPv4(string given, string stored) =>
        Assert.Equal(IPAddress.Parse(stored), _writer.CreateRow(Admin, new AdminAuditEntry("roles.update", "role", "1"), IPAddress.Parse(given), "corr").Ip);
}
