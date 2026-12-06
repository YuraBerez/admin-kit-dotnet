using AdminKit.TestModule;
using AdminKit.Users;
using Microsoft.Extensions.Logging;

namespace AdminKit.Tests.Users;

public sealed class AdminUserServiceTests
{
    [Fact]
    public async Task Every_store_call_gets_a_new_scope_that_sees_the_acting_admin_the_ip_and_the_correlation_id()
    {
        await using var kit = new UserTestKit().AllowRead("customer");

        await kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery());
        await kit.Users.FindAsync(kit.Type("customer"), "c-1");

        var calls = kit.Data.Calls.ToList();
        Assert.Equal(2, calls.Count);
        Assert.NotEqual(calls[0].StoreInstance, calls[1].StoreInstance);
        Assert.All(calls, c =>
        {
            Assert.Equal("admin-7", c.ActorId);
            Assert.Equal(UserTestKit.Ip, c.RemoteIp);
            Assert.Equal(kit.Context.CorrelationId, c.CorrelationId);
        });
        Assert.Equal(2, kit.Data.Created);
        Assert.Equal(2, kit.Data.Disposed);
    }

    [Fact]
    public async Task The_permission_of_the_type_is_checked_before_the_store_is_called()
    {
        await using var kit = new UserTestKit().AllowRead("partner");

        var search = await Assert.ThrowsAsync<AdminForbiddenException>(() => kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery()));
        var find = await Assert.ThrowsAsync<AdminForbiddenException>(() => kit.Users.FindAsync(kit.Type("customer"), "c-1"));

        Assert.Equal("users.customer.read", search.Permission);
        Assert.Equal("users.customer.read", find.Permission);
        Assert.Empty(kit.Data.Calls);
        Assert.Equal(0, kit.Data.Created);
    }

    [Fact]
    public async Task An_invalid_query_is_refused_before_the_permission_check_and_the_store()
    {
        await using var kit = new UserTestKit().AllowRead("customer");

        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery { PageSize = 101 }));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery { SortBy = "website" }));

        Assert.Empty(kit.Authorization.Checks);
        Assert.Empty(kit.Data.Calls);
    }

    [Fact]
    public async Task One_store_class_under_two_keys_never_gives_a_user_of_the_other_type()
    {
        // Cross-type IDOR: customer and partner are the same FakeUserStore class; it filters by [ServiceKey].
        await using var kit = new UserTestKit().AllowRead("customer").AllowRead("partner");

        var customers = await kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery { PageSize = 100 });
        var partnerByCustomer = await kit.Users.FindAsync(kit.Type("customer"), "p-1");
        var partner = await kit.Users.FindAsync(kit.Type("partner"), "p-1");

        Assert.Equal(["Ada Customer", "Bob Customer"], customers.Items.Select(u => u.DisplayName));
        Assert.Null(partnerByCustomer);
        Assert.Equal("Pat Partner", partner!.DisplayName);
        Assert.Equal(["customer", "customer", "partner"], kit.Data.Calls.Select(c => c.Type));
    }

    [Fact]
    public async Task A_store_that_returns_another_user_than_the_one_asked_for_gives_not_found()
    {
        await using var kit = new UserTestKit().AllowRead("customer");

        // The fake store finds IDs exactly; an ID of another case is another ID.
        Assert.Null(await kit.Users.FindAsync(kit.Type("customer"), "C-1"));
        Assert.Null(await kit.Users.FindAsync(kit.Type("customer"), string.Empty));
        Assert.Null(await kit.Users.FindAsync(kit.Type("customer"), new string('x', 201)));
        Assert.Single(kit.Data.Calls);
    }

    [Fact]
    public async Task A_store_that_answers_after_the_timeout_gives_a_timeout_error()
    {
        await using var kit = new UserTestKit(timeout: TimeSpan.FromSeconds(5)).AllowRead("customer");
        kit.Data.Gate = new TaskCompletionSource();

        var call = kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery());
        kit.Time.Advance(TimeSpan.FromSeconds(5));

        var ex = await Assert.ThrowsAsync<AdminUserStoreException>(() => call);
        Assert.True(ex.TimedOut);
        // The store honors the token, but its cancellation can finish just after the timeout
        // returns; then the scope is disposed by the background wait, a moment later.
        for (var i = 0; i < 200 && kit.Data.Disposed == 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(1, kit.Data.Disposed);
        Assert.Contains(kit.Logs.Entries, e => e.EventId == 121 && e.Level == LogLevel.Warning);
        Assert.DoesNotContain(kit.Logs.Entries, e => e.EventId == 122);
    }

    [Fact]
    public async Task A_store_that_ignores_cancellation_still_times_out_on_time_and_its_scope_ends_with_the_call()
    {
        await using var kit = new UserTestKit(timeout: TimeSpan.FromSeconds(5)).AllowRead("customer");
        kit.Data.Gate = new TaskCompletionSource();
        kit.Data.HonorCancellation = false;

        var call = kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery());
        kit.Time.Advance(TimeSpan.FromSeconds(5));

        var ex = await Assert.ThrowsAsync<AdminUserStoreException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(ex.TimedOut);
        Assert.Equal(0, kit.Data.Disposed);
        kit.Time.Advance(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => kit.Logs.Entries.Any(e => e.EventId == 122 && e.Level == LogLevel.Warning && e.Message.Contains("'customer'", StringComparison.Ordinal)));

        kit.Data.Gate.SetResult();
        await WaitUntilAsync(() => kit.Data.Disposed == 1);
    }

    [Fact]
    public async Task A_store_that_honors_cancellation_but_needs_a_moment_to_stop_is_not_reported()
    {
        await using var kit = new UserTestKit(timeout: TimeSpan.FromSeconds(5)).AllowRead("customer");
        kit.Data.Gate = new TaskCompletionSource();
        kit.Data.StopGate = new TaskCompletionSource();

        var call = kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery());
        kit.Time.Advance(TimeSpan.FromSeconds(5));
        var ex = await Assert.ThrowsAsync<AdminUserStoreException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(ex.TimedOut);

        kit.Time.Advance(TimeSpan.FromSeconds(1));
        kit.Data.StopGate.SetResult();
        await WaitUntilAsync(() => kit.Data.Disposed == 1);
        kit.Time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(50);
        Assert.DoesNotContain(kit.Logs.Entries, e => e.EventId == 122);
    }

    [Fact]
    public async Task A_store_that_throws_its_own_cancellation_is_a_store_failure_and_not_a_cancel()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.Throw = new TaskCanceledException("http client timeout");

        var ex = await Assert.ThrowsAsync<AdminUserStoreException>(() => kit.Users.FindAsync(kit.Type("customer"), "c-1"));

        Assert.False(ex.TimedOut);
        Assert.IsType<TaskCanceledException>(ex.InnerException);
        Assert.Contains(kit.Logs.Entries, e => e.EventId == 120 && e.Level == LogLevel.Error && e.Message.Contains("find", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cancel_by_the_caller_is_not_a_timeout()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.Gate = new TaskCompletionSource();
        using var cancel = new CancellationTokenSource();

        var call = kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery(), cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.DoesNotContain(kit.Logs.Entries, e => e.EventId == 121);
    }

    [Fact]
    public async Task A_store_exception_is_logged_with_the_type_operation_and_user_and_not_the_query()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.Throw = new InvalidOperationException("store down");

        var search = await Assert.ThrowsAsync<AdminUserStoreException>(() => kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery { Search = "ada@example.com" }));
        var find = await Assert.ThrowsAsync<AdminUserStoreException>(() => kit.Users.FindAsync(kit.Type("customer"), "c-1"));

        Assert.False(search.TimedOut);
        Assert.IsType<InvalidOperationException>(search.InnerException);
        var errors = kit.Logs.Entries.Where(e => e.EventId == 120).ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal(LogLevel.Error, e.Level));
        Assert.Contains("(user c-1)", errors[1].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(kit.Logs.Entries, e => e.Message.Contains("ada@example.com", StringComparison.Ordinal));
        Assert.Equal(2, kit.Data.Disposed);
    }

    [Fact]
    public async Task A_forbidden_exception_of_the_store_is_not_a_store_error()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.Throw = new AdminForbiddenException("x.y", AdminForbiddenReason.MfaRequired);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery()));
        Assert.DoesNotContain(kit.Logs.Entries, e => e.EventId == 120);
    }

    [Fact]
    public async Task Bad_items_are_skipped_and_items_over_the_page_size_are_dropped()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.ExtraItems =
        [
            new AdminUserSummary { Id = string.Empty, DisplayName = "No ID" },
            new AdminUserSummary { Id = "x-1", DisplayName = " " },
            new AdminUserSummary { Id = new string('x', 201), DisplayName = "Long ID" },
            new AdminUserSummary { Id = "x-2", DisplayName = "Extra" },
        ];

        var list = await kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery { PageSize = 2 });

        Assert.Equal(["Ada Customer", "Bob Customer"], list.Items.Select(u => u.DisplayName));
        Assert.Contains(kit.Logs.Entries, e => e.EventId == 123);
        Assert.Contains(kit.Logs.Entries, e => e.EventId == 124);
    }

    [Fact]
    public async Task A_repeated_id_in_a_page_is_skipped_with_a_warning()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.ExtraItems = [new AdminUserSummary { Id = "c-1", DisplayName = "Ada again" }, new AdminUserSummary { Id = "C-1", DisplayName = "Other case" }];

        var list = await kit.Users.SearchAsync(kit.Type("customer"), new AdminUserQuery());

        Assert.Equal(["c-1", "c/2+x", "C-1"], list.Items.Select(u => u.Id));
        Assert.Equal("Ada Customer", list.Items[0].DisplayName);
        Assert.Single(kit.Logs.Entries, e => e.EventId == 123);
    }

    [Fact]
    public async Task The_read_only_store_reads_and_a_search_passes_the_checked_query()
    {
        await using var kit = new UserTestKit().AllowRead("customer").AllowRead("readonly");
        var query = new AdminUserQuery
        {
            Search = "ada",
            Filters = new Dictionary<string, object> { ["plan"] = "pro", ["verified"] = true },
            Blocked = false,
            SortBy = "plan",
            SortDescending = true,
            PageIndex = 0,
            PageSize = 50,
        };

        var list = await kit.Users.SearchAsync(kit.Type("customer"), query);
        var none = await kit.Users.SearchAsync(kit.Type("readonly"), new AdminUserQuery());

        Assert.Equal("Ada Customer", Assert.Single(list.Items).DisplayName);
        Assert.Equal(1, list.TotalCount);
        Assert.Empty(none.Items);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
