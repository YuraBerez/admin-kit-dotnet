using System.Text.Json;
using AdminKit.Audit;
using AdminKit.TestModule;
using AdminKit.Users;

namespace AdminKit.Tests.Users;

/// <summary>The writes of <see cref="AdminUserService"/>: checks, the permission on the database path, the type scope guard, the audit shapes and the errors.</summary>
public sealed class AdminUserWriteTests
{
    private static readonly AdminUserDetails Ada = new()
    {
        Id = "c-1",
        DisplayName = "Ada Customer",
        Email = "ada@example.com",
        Version = "v1",
        Values = new Dictionary<string, object?> { ["plan"] = "pro", ["note"] = "old note", ["score"] = 7L },
    };

    [Fact]
    public async Task A_profile_edit_checks_read_and_edit_in_a_unit_then_finds_and_writes_in_one_scope_and_audits_keys_and_audited_values()
    {
        await using var kit = new UserTestKit().Allow("customer", "edit");

        var result = await kit.Users.UpdateProfileAsync(kit.Type("customer"), Ada, new Dictionary<string, object?> { ["plan"] = "free", ["note"] = "new note" }, "  ticket 7 ");

        Assert.True(result.Succeeded);
        Assert.Equal(["users.customer.read", "users.customer.edit"], kit.Authorization.CheckedInUnit);
        var change = Assert.IsType<AdminUserProfileChange>(Assert.Single(kit.Data.Requests));
        Assert.Equal("c-1", change.UserId);
        Assert.Equal("v1", change.Version);
        Assert.Equal("ticket 7", change.Reason);
        Assert.Equal(["note", "plan"], change.Changes.Keys.Order(StringComparer.Ordinal));
        var calls = kit.Data.Calls.ToList();
        Assert.Equal(["find", "edit"], calls.Select(c => c.Operation));
        Assert.Equal(calls[0].StoreInstance, calls[1].StoreInstance);
        Assert.Equal("admin-7", calls[1].ActorId);
        Assert.Equal(kit.Data.Created, kit.Data.Disposed);

        var (entry, audit, failure) = Assert.Single(kit.Audit.Entries);
        Assert.Null(failure);
        Assert.Equal(("users.customer.edit", "customer", "c-1", "ticket 7"), (entry.Action, entry.TargetType, entry.TargetId, entry.Reason));
        Assert.Equal(AdminAuditOutcome.Succeeded, audit!.Outcome);

        // Keys of every changed field; values only of fields with AuditValues (plan), never of note.
        var before = Json(entry.Before);
        var after = Json(audit.After);
        Assert.Equal("""{"changed":["plan","note"],"values":{"plan":"pro"}}""", before);
        Assert.Equal("""{"changed":["plan","note"],"values":{"plan":"free"}}""", after);
        Assert.DoesNotContain("note\":\"", before + after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_email_change_audits_no_address_and_says_if_the_old_address_is_told()
    {
        await using var kit = new UserTestKit(b => b.AddUserStore<FakeUserStore>("customer", t =>
        {
            t.DisplayName = "Customers";
            t.NotifiesOldEmail = true;
        })).Allow("customer", "change_email");

        var result = await kit.Users.RequestEmailChangeAsync(kit.Type("customer"), Ada, "ada.new@example.com", " moved ");

        Assert.True(result.Succeeded);
        Assert.Equal(["users.customer.read", "users.customer.change_email"], kit.Authorization.CheckedInUnit);
        var change = Assert.IsType<AdminUserEmailChange>(Assert.Single(kit.Data.Requests));
        Assert.Equal(("c-1", "ada.new@example.com", "moved"), (change.UserId, change.NewEmail, change.Reason));
        var (entry, audit, _) = Assert.Single(kit.Audit.Entries);
        Assert.Equal(("users.customer.change_email", "customer", "c-1", "moved"), (entry.Action, entry.TargetType, entry.TargetId, entry.Reason));
        Assert.Null(entry.Before);
        Assert.Equal("""{"pendingConfirmation":true,"oldAddressNotified":true}""", Json(audit!.After));
        Assert.DoesNotContain("@", Json(entry.Before) + Json(entry.After) + Json(audit.After) + audit.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_of_another_type_is_not_found_by_the_guard_and_the_write_method_is_not_called()
    {
        // customer and partner are one FakeUserStore class under two keys; p-1 is a partner.
        await using var kit = new UserTestKit().Allow("customer", "change_email").Allow("customer", "edit");
        var partner = new AdminUserDetails { Id = "p-1", DisplayName = "Pat Partner", Email = "pat@example.com" };

        var email = await kit.Users.RequestEmailChangeAsync(kit.Type("customer"), partner, "pat.new@example.com", "reason");
        var edit = await kit.Users.UpdateProfileAsync(kit.Type("customer"), partner, new Dictionary<string, object?> { ["score"] = 1L }, null);

        Assert.Equal(AdminUserError.NotFound, email.Error);
        Assert.Equal(AdminUserError.NotFound, edit.Error);
        Assert.Equal(0, kit.Data.Writes);
        Assert.Equal(["find", "find"], kit.Data.Calls.Select(c => c.Operation));
        Assert.All(kit.Audit.Entries, e => Assert.Equal((AdminAuditOutcome.Failed, "not_found"), (e.Result!.Outcome, e.Result.Reason)));
    }

    [Fact]
    public async Task Invalid_input_is_refused_before_any_permission_check_store_call_or_audit()
    {
        await using var kit = new UserTestKit().Allow("customer", "change_email").Allow("customer", "edit");
        var customer = kit.Type("customer");

        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.RequestEmailChangeAsync(customer, Ada, "not-an-email", "reason"));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.RequestEmailChangeAsync(customer, Ada, "ADA@example.com", "reason"));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.RequestEmailChangeAsync(customer, Ada, "new@example.com", "  "));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.UpdateProfileAsync(customer, Ada, new Dictionary<string, object?>(), null));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.UpdateProfileAsync(customer, Ada, new Dictionary<string, object?> { ["verified"] = true }, null));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.UpdateProfileAsync(customer, Ada, new Dictionary<string, object?> { ["score"] = 101L }, null));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.UpdateProfileAsync(customer, Ada, new Dictionary<string, object?> { ["website"] = "javascript:alert(1)" }, null));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.UpdateProfileAsync(customer, Ada, new Dictionary<string, object?> { ["unknown"] = "x" }, null));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.UpdateProfileAsync(customer, Ada, new Dictionary<string, object?> { ["score"] = 1L }, new string('r', 1001)));

        Assert.Empty(kit.Authorization.Checks);
        Assert.Empty(kit.Data.Calls);
        Assert.Empty(kit.Audit.Entries);
    }

    [Fact]
    public async Task A_denied_write_throws_before_the_store_and_the_audit_and_keeps_the_reason()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Authorization.Denial = AdminForbiddenReason.MfaRequired;

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => kit.Users.RequestEmailChangeAsync(kit.Type("customer"), Ada, "new@example.com", "reason"));

        Assert.Equal(("users.customer.change_email", AdminForbiddenReason.MfaRequired), (ex.Permission, ex.Reason));
        Assert.Empty(kit.Data.Calls);
        Assert.Empty(kit.Audit.Entries);
    }

    [Fact]
    public async Task A_type_without_the_capability_refuses_the_write()
    {
        await using var kit = new UserTestKit().AllowRead("readonly");
        var user = new AdminUserDetails { Id = "r-1", DisplayName = "R" };

        await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Users.RequestEmailChangeAsync(kit.Type("readonly"), user, "new@example.com", "reason"));
        Assert.Empty(kit.Data.Calls);
    }

    [Theory]
    [InlineData(AdminUserError.Conflict, "conflict")]
    [InlineData(AdminUserError.Rejected, "rejected")]
    [InlineData(AdminUserError.Invalid, "invalid (plan, score)")]
    public async Task A_store_failure_is_audited_with_its_code_and_never_with_the_store_message(AdminUserError error, string reason)
    {
        await using var kit = new UserTestKit().Allow("customer", "edit");
        kit.Data.WriteResult = error switch
        {
            AdminUserError.Conflict => AdminUserResult.Conflict("ada@example.com is in use"),
            AdminUserError.Rejected => AdminUserResult.Rejected("Ada is on hold"),
            _ => AdminUserResult.Invalid(new Dictionary<string, string> { ["score"] = "Too high for Ada", ["plan"] = "No", ["secret_x"] = "dropped" }, "Ada failed"),
        };

        var result = await kit.Users.UpdateProfileAsync(kit.Type("customer"), Ada, new Dictionary<string, object?> { ["score"] = 9L }, null);

        Assert.Equal(error, result.Error);
        var audit = Assert.Single(kit.Audit.Entries).Result!;
        Assert.Equal((AdminAuditOutcome.Failed, reason), (audit.Outcome, audit.Reason));
        Assert.Null(audit.After);
    }

    [Fact]
    public async Task A_store_exception_is_audited_as_failed_with_its_type_and_surfaces_as_a_store_error()
    {
        await using var kit = new UserTestKit().Allow("customer", "edit");
        kit.Data.Throw = new TimeoutException("db for ada@example.com");

        var ex = await Assert.ThrowsAsync<AdminUserStoreException>(() => kit.Users.UpdateProfileAsync(kit.Type("customer"), Ada, new Dictionary<string, object?> { ["score"] = 9L }, null));

        Assert.False(ex.TimedOut);
        Assert.Equal("TimeoutException", Assert.Single(kit.Audit.Entries).Failure);
        Assert.Contains(kit.Logs.Entries, e => e.EventId == 120 && e.Message.Contains("'customer' failed in edit (user c-1)", StringComparison.Ordinal));
        Assert.DoesNotContain(kit.Logs.Entries, e => e.Message.Contains("ada@example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_timed_out_write_is_audited_as_failed_with_the_cancel_and_surfaces_as_a_timeout()
    {
        await using var kit = new UserTestKit(timeout: TimeSpan.FromSeconds(5)).Allow("customer", "edit");
        kit.Data.Gate = new TaskCompletionSource();

        var call = kit.Users.UpdateProfileAsync(kit.Type("customer"), Ada, new Dictionary<string, object?> { ["score"] = 9L }, null);

        // The store holds the call at the gate, so the timeout timer exists. Only then the clock moves.
        await SpinUntilAsync(() => !kit.Data.Calls.IsEmpty);
        kit.Time.Advance(TimeSpan.FromSeconds(5));

        var ex = await Assert.ThrowsAsync<AdminUserStoreException>(() => call);
        Assert.True(ex.TimedOut);

        // The call returns when the timeout fires; the cancelled write then writes its failed audit
        // entry. The scope ends after that, so wait for the scope instead of racing the entry.
        await SpinUntilAsync(() => kit.Data.Disposed == 1);
        var failure = Assert.Single(kit.Audit.Entries).Failure;
        Assert.EndsWith("CanceledException", failure, StringComparison.Ordinal);
        Assert.Equal(0, kit.Data.Writes);
    }

    [Fact]
    public void The_result_mapper_gives_success_with_after_and_failure_codes_without_messages()
    {
        var type = AdminUserType.Create("customer", typeof(FakeUserStore), new AdminUserTypeOptions { DisplayName = "Customers" });

        Assert.Equal(AdminAuditOutcome.Succeeded, AdminUserAudit.Result(type, AdminUserResult.Success(), "after").Outcome);
        Assert.Equal("after", AdminUserAudit.Result(type, AdminUserResult.Success(), "after").After);
        Assert.Equal("not_found", AdminUserAudit.Result(type, AdminUserResult.NotFound(), "after").Reason);
        Assert.Equal("invalid", AdminUserAudit.Result(type, AdminUserResult.Invalid(new Dictionary<string, string> { ["x"] = "m" }), null).Reason);
        Assert.Null(AdminUserAudit.Result(type, AdminUserResult.Conflict("message"), "after").After);
    }

    private static async Task SpinUntilAsync(Func<bool> condition)
    {
        // No wall-clock assumption: yield until the condition holds; the test timeout ends a hang.
        while (!condition())
        {
            await Task.Yield();
        }
    }

    private static string Json(object? value) => value is null ? string.Empty : AdminAuditRedactor.ToJson(value, out _) ?? JsonSerializer.Serialize(value);
}
