using System.Globalization;
using System.Text.Json;
using AdminKit.Audit;
using AdminKit.Modules;
using AdminKit.TestModule;
using AdminKit.Tests.Modules;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Users;

/// <summary>The built-in user actions (block, unblock, reset password) through the real action runner and user service.</summary>
public sealed class AdminUserActionTests
{
    [Fact]
    public async Task Each_type_gets_the_actions_of_its_capabilities_with_confirmation_reason_scope_and_user_type()
    {
        await using var kit = new UserTestKit();
        var actions = kit.Services.GetRequiredService<AdminModuleCatalog>().Actions;

        var customer = actions.Where(a => a.Action.UserType == "customer").ToList();
        Assert.Equal(["users.customer.block", "users.customer.unblock", "users.customer.reset_password"], customer.Select(a => a.Action.Id));
        Assert.Equal(["users.customer.block", "users.customer.block", "users.customer.reset_password"], customer.Select(a => a.Action.Permission));
        Assert.Equal([AdminActionScope.RowAndBulk, AdminActionScope.RowAndBulk, AdminActionScope.Row], customer.Select(a => a.Action.Scope));
        Assert.Equal(["UserActionBlock", "UserActionUnblock", "UserActionResetPassword"], customer.Select(a => a.Action.Title));
        Assert.All(customer, a => Assert.True(a.Action.RequiresConfirmation && a.Action.RequiresReason));
        Assert.All(customer, a => Assert.Equal("users", a.Module.Id));
        Assert.DoesNotContain(actions, a => a.Action.UserType == "readonly");
        Assert.Empty(kit.Services.GetRequiredService<AdminModuleCatalog>().Errors);
        Assert.Empty(kit.Catalog.Errors);
    }

    [Fact]
    public async Task A_capability_turned_off_registers_no_action()
    {
        await using var kit = new UserTestKit(b => b.AddUserStore<FakeUserStore>("customer", t =>
        {
            t.DisplayName = "Customers";
            t.Capabilities = AdminUserCapabilities.ResetPassword;
        }));

        Assert.Equal(["users.customer.reset_password"], kit.Services.GetRequiredService<AdminModuleCatalog>().Actions.Select(a => a.Action.Id));
    }

    [Fact]
    public async Task An_action_for_a_user_type_that_is_not_registered_fails_the_start()
    {
        await using var kit = new UserTestKit(b => b
            .AddUserStore<FakeUserStore>("customer", t => t.DisplayName = "Customers")
            .AddModule(new LambdaModule("shop", m => m
                .AddPermission("shop.read", "Read", AdminBuiltInRoles.Admin)
                .AddAction(new AdminActionDefinition<AdminUserRef> { Id = "shop.flag", Title = "Flag", Permission = "shop.read", UserType = "vendor", RunAsync = (_, _) => Task.FromResult(AdminActionResult.Success()) }))));

        Assert.Contains(kit.Catalog.Errors, e => e.Contains("the action 'shop.flag' has the user type 'vendor', which is not registered", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_block_checks_on_the_database_path_finds_then_writes_in_one_scope_and_is_audited_once_by_the_runner()
    {
        await using var kit = new UserTestKit().Allow("customer", "block");

        var run = await Runner(kit).RunAsync("users.customer.block", new("customer", "c-1"), "  ticket 7 ");

        Assert.Equal(AdminActionStatus.Succeeded, run.Status);
        Assert.Equal("UserBlockedDone", run.Message);
        Assert.Equal(["users.customer.block", "users.customer.read", "users.customer.block"], kit.Authorization.CheckedInUnit);
        var change = Assert.IsType<AdminUserBlockChange>(Assert.Single(kit.Data.Requests));
        Assert.Equal(("c-1", true, "ticket 7"), (change.UserId, change.Blocked, change.Reason));
        var calls = kit.Data.Calls.ToList();
        Assert.Equal(["find", "block"], calls.Select(c => c.Operation));
        Assert.Equal(calls[0].StoreInstance, calls[1].StoreInstance);
        Assert.Equal("admin-7", calls[1].ActorId);

        var (entry, audit, failure) = Assert.Single(kit.Audit.Entries);
        Assert.Null(failure);
        Assert.Equal(("users.customer.block", "customer", "c-1", "ticket 7"), (entry.Action, entry.TargetType, entry.TargetId, entry.Reason));
        Assert.Equal(AdminAuditOutcome.Succeeded, audit!.Outcome);
        Assert.Equal("""{"blocked":true}""", Json(audit.After));
    }

    [Fact]
    public async Task An_unblock_and_a_password_reset_send_their_requests()
    {
        await using var kit = new UserTestKit().Allow("customer", "block").Allow("customer", "reset_password");

        var unblock = await Runner(kit).RunAsync("users.customer.unblock", new("customer", "c/2+x"), "appeal");
        var reset = await Runner(kit).RunAsync("users.customer.reset_password", new("customer", "c-1"), "asked by phone");

        Assert.Equal(("UserUnblockedDone", "UserPasswordResetSent"), (unblock.Message, reset.Message));
        var requests = kit.Data.Requests.ToList();
        Assert.Equal(("c/2+x", false, "appeal"), (((AdminUserBlockChange)requests[0]).UserId, ((AdminUserBlockChange)requests[0]).Blocked, ((AdminUserBlockChange)requests[0]).Reason));
        Assert.Equal(("c-1", "asked by phone"), (((AdminUserPasswordReset)requests[1]).UserId, ((AdminUserPasswordReset)requests[1]).Reason));
        Assert.Equal(
            [("users.customer.unblock", """{"blocked":false}"""), ("users.customer.reset_password", string.Empty)],
            kit.Audit.Entries.Select(e => (e.Entry.Action, Json(e.Result!.After))));
    }

    [Theory]
    [InlineData(AdminUserError.Conflict, "conflict", "UserActionConflict")]
    [InlineData(AdminUserError.Invalid, "invalid", "UserWriteInvalid")]
    [InlineData(AdminUserError.NotFound, "not_found", "UserWriteNotFound")]
    public async Task A_store_failure_is_audited_with_its_code_and_the_admin_sees_the_general_text(AdminUserError error, string reason, string message)
    {
        await using var kit = new UserTestKit().Allow("customer", "block");
        kit.Data.WriteResult = error switch
        {
            AdminUserError.Conflict => AdminUserResult.Conflict(),
            AdminUserError.Invalid => AdminUserResult.Invalid(new Dictionary<string, string>()),
            _ => AdminUserResult.NotFound(),
        };

        var run = await Runner(kit).RunAsync("users.customer.block", new("customer", "c-1"), "fraud");

        Assert.Equal((AdminActionStatus.Failed, message), (run.Status, run.Message));
        var audit = Assert.Single(kit.Audit.Entries).Result!;
        Assert.Equal((AdminAuditOutcome.Failed, reason), (audit.Outcome, audit.Reason));
        Assert.Null(audit.After);
    }

    [Fact]
    public async Task A_store_message_is_shown_and_never_audited()
    {
        await using var kit = new UserTestKit().Allow("customer", "block");
        kit.Data.WriteResult = AdminUserResult.Conflict("ada@example.com is already blocked");

        var run = await Runner(kit).RunAsync("users.customer.block", new("customer", "c-1"), "fraud");

        Assert.Equal("ada@example.com is already blocked", run.Message);
        var (entry, audit, _) = Assert.Single(kit.Audit.Entries);
        Assert.Equal("conflict", audit!.Reason);
        Assert.DoesNotContain("@", Json(entry.Before) + Json(audit.After) + audit.Reason + entry.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_of_another_type_is_not_found_and_the_write_method_is_not_called()
    {
        // customer and partner are one FakeUserStore class under two keys; p-1 is a partner.
        await using var kit = new UserTestKit().Allow("customer", "block");

        var run = await Runner(kit).RunAsync("users.customer.block", new("customer", "p-1"), "fraud");

        Assert.Equal((AdminActionStatus.Failed, "UserWriteNotFound"), (run.Status, run.Message));
        Assert.Equal(0, kit.Data.Writes);
        Assert.Equal(["find"], kit.Data.Calls.Select(c => c.Operation));
        Assert.Equal("not_found", Assert.Single(kit.Audit.Entries).Result!.Reason);
    }

    [Fact]
    public async Task A_target_of_another_type_is_refused_by_the_runner()
    {
        await using var kit = new UserTestKit().Allow("customer", "block");

        var run = await Runner(kit).RunAsync("users.customer.block", new("partner", "p-1"), "fraud");

        Assert.Equal((AdminActionStatus.Refused, AdminActionRefusal.Target), (run.Status, run.Refusal));
        Assert.Empty(kit.Data.Calls);
        Assert.Empty(kit.Audit.Entries);
    }

    [Fact]
    public async Task Without_a_reason_or_without_the_permission_nothing_runs()
    {
        await using var kit = new UserTestKit().AllowRead("customer");

        var noReason = await Runner(kit).RunAsync("users.customer.block", new("customer", "c-1"), "  ");
        var denied = await Runner(kit).RunAsync("users.customer.block", new("customer", "c-1"), "fraud");

        Assert.Equal(AdminActionRefusal.Reason, noReason.Refusal);
        Assert.Equal(AdminActionStatus.Forbidden, denied.Status);
        Assert.Empty(kit.Data.Calls);
        Assert.Empty(kit.Audit.Entries);
    }

    [Fact]
    public async Task The_block_permission_without_read_is_denied_by_the_service_and_audited_as_failed()
    {
        await using var kit = new UserTestKit();
        kit.Authorization.Allowed.Add("users.customer.block");

        var run = await Runner(kit).RunAsync("users.customer.block", new("customer", "c-1"), "fraud");

        Assert.Equal(AdminActionStatus.Forbidden, run.Status);
        Assert.Empty(kit.Data.Calls);
        Assert.Equal("AdminForbiddenException", Assert.Single(kit.Audit.Entries).Failure);
    }

    [Fact]
    public async Task A_password_reset_is_row_only()
    {
        await using var kit = new UserTestKit().Allow("customer", "reset_password");

        var bulk = await Runner(kit).RunBulkAsync("users.customer.reset_password", [new("customer", "c-1")], "reason");

        Assert.Equal(AdminActionRefusal.Scope, bulk.Refusal);
        Assert.Empty(kit.Data.Calls);
    }

    [Fact]
    public async Task A_bulk_block_runs_each_user_with_its_own_check_and_audit_and_a_failure_does_not_stop_the_others()
    {
        await using var kit = new UserTestKit().Allow("customer", "block");
        kit.Data.ResultFor["c/2+x"] = AdminUserResult.Conflict();

        var bulk = await Runner(kit).RunBulkAsync("users.customer.block", [new("customer", "c-1"), new("customer", "c/2+x"), new("customer", "p-1")], "spam wave");

        Assert.Equal([AdminActionStatus.Succeeded, AdminActionStatus.Failed, AdminActionStatus.Failed], bulk.Runs.Select(r => r.Status));
        Assert.Equal(
            [("c-1", AdminAuditOutcome.Succeeded, null), ("c/2+x", AdminAuditOutcome.Failed, "conflict"), ("p-1", AdminAuditOutcome.Failed, "not_found")],
            kit.Audit.Entries.Select(e => (e.Entry.TargetId, e.Result!.Outcome, e.Result.Reason)));
        Assert.Equal(3, kit.Authorization.CheckedInUnit.Count(p => p == "users.customer.read"));
        Assert.Equal(2, kit.Data.Writes);
    }

    [Fact]
    public async Task A_bulk_block_of_more_than_100_users_is_refused_before_any_run()
    {
        await using var kit = new UserTestKit().Allow("customer", "block");
        var targets = Enumerable.Range(0, 101).Select(i => new AdminUserRef("customer", i.ToString(CultureInfo.InvariantCulture))).ToList();

        var bulk = await Runner(kit).RunBulkAsync("users.customer.block", targets, "spam wave");

        Assert.Equal(AdminActionRefusal.BulkLimit, bulk.Refusal);
        Assert.Empty(kit.Authorization.Checks);
        Assert.Empty(kit.Data.Calls);
        Assert.Empty(kit.Audit.Entries);
    }

    [Fact]
    public async Task A_store_exception_is_audited_with_its_type_and_the_admin_sees_the_write_error()
    {
        await using var kit = new UserTestKit().Allow("customer", "block");
        kit.Data.Throw = new InvalidOperationException("db for ada@example.com");

        var run = await Runner(kit).RunAsync("users.customer.block", new("customer", "c-1"), "fraud");

        Assert.Equal((AdminActionStatus.Failed, "UserWriteFailed"), (run.Status, run.Message));
        Assert.Equal("InvalidOperationException", Assert.Single(kit.Audit.Entries).Result!.Reason);
        Assert.Single(kit.Logs.Entries, e => e.EventId == 120 && e.Message.Contains("'customer' failed in block (user c-1)", StringComparison.Ordinal));
        Assert.DoesNotContain(kit.Logs.Entries, e => e.Message.Contains("ada@example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_timed_out_block_is_audited_as_failed_with_the_cancel_and_the_admin_sees_the_timeout_text()
    {
        await using var kit = new UserTestKit(timeout: TimeSpan.FromSeconds(5)).Allow("customer", "block");
        kit.Data.Gate = new TaskCompletionSource();

        var call = Runner(kit).RunAsync("users.customer.block", new("customer", "c-1"), "fraud");
        kit.Time.Advance(TimeSpan.FromSeconds(5));
        var run = await call;

        Assert.Equal((AdminActionStatus.Failed, "UserWriteTimeout"), (run.Status, run.Message));
        Assert.EndsWith("CanceledException", Assert.Single(kit.Audit.Entries).Result!.Reason, StringComparison.Ordinal);
        Assert.Equal(0, kit.Data.Writes);
    }

    [Fact]
    public async Task Invalid_service_input_is_refused_before_any_check_or_store_call()
    {
        await using var kit = new UserTestKit().Allow("customer", "block").Allow("customer", "reset_password");
        var customer = kit.Type("customer");

        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.SetBlockedAsync(customer, string.Empty, true, "reason"));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.SetBlockedAsync(customer, new string('x', 201), true, "reason"));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.SetBlockedAsync(customer, "c-1", true, " "));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.SendPasswordResetAsync(customer, "c-1", new string('r', 1001)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Users.SetBlockedAsync(kit.Type("readonly"), "r-1", true, "reason"));

        Assert.Empty(kit.Authorization.Checks);
        Assert.Empty(kit.Data.Calls);
    }

    [Fact]
    public void The_result_mapper_shows_the_store_message_in_the_type_strings_and_audits_only_the_code()
    {
        var type = AdminUserType.Create("customer", typeof(FakeUserStore), new AdminUserTypeOptions { DisplayName = "Customers" });

        var success = AdminUserActions.Result(type, AdminUserResult.Success(), "after", "Done", m => "T:" + m);
        var rejected = AdminUserActions.Result(type, AdminUserResult.Rejected("no_address"), "after", "Done", m => "T:" + m);
        var notFound = AdminUserActions.Result(type, AdminUserResult.NotFound(), "after", "Done", m => "T:" + m);

        Assert.Equal((true, "Done", "after"), (success.Succeeded, success.Message, success.After));
        Assert.Equal((false, "T:no_address", "rejected", null), (rejected.Succeeded, rejected.Message, rejected.AuditReason, rejected.After));
        Assert.Equal(("UserWriteNotFound", "not_found"), (notFound.Message, notFound.AuditReason));
    }

    private static AdminActionRunner Runner(UserTestKit kit) => kit.Circuit.ServiceProvider.GetRequiredService<AdminActionRunner>();

    private static string Json(object? value) => value is null ? string.Empty : AdminAuditRedactor.ToJson(value, out _) ?? JsonSerializer.Serialize(value);
}
