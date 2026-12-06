using System.Net;
using AdminKit.Modules;
using AdminKit.Tests.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit.Tests.Modules;

/// <summary>The action runner on fakes: the checks of every run, the audit mapping, bulk and cancel.</summary>
public sealed class AdminActionRunnerTests
{
    private static readonly AdminUserRef Customer = new("customer", "42");
    private readonly FakeAuthorization _authorization = new() { Granted = { "shop.read" } };
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeAuditLog _audit = new();
    private readonly ListLogger<AdminActionRunner> _log = new();

    [Fact]
    public async Task A_success_is_audited_as_succeeded_with_the_after_snapshot_and_the_reason()
    {
        AdminActionContext<AdminUserRef>? seen = null;
        var runner = Runner(ActionKit.Action("shop.block", requiresReason: true, run: (c, _) =>
        {
            seen = c;
            return Task.FromResult(AdminActionResult.Success(new { Blocked = true }, "Blocked"));
        }));

        var run = await runner.RunAsync("shop.block", Customer, "  fraud  ");

        Assert.Equal(new AdminActionRun(Customer, AdminActionStatus.Succeeded, Message: "Blocked"), run);
        Assert.Equal(Customer, seen!.Target);
        Assert.Equal("fraud", seen.Reason);
        Assert.Equal("admin-1", seen.Actor.Id);
        Assert.NotNull(seen.Services);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("shop.block", "customer", "42", "fraud"), (entry.Entry.Action, entry.Entry.TargetType, entry.Entry.TargetId, entry.Entry.Reason));
        Assert.Equal(AdminAuditOutcome.Succeeded, entry.Result!.Outcome);
        Assert.Null(entry.Result.Reason);
        Assert.Equal("{ Blocked = True }", entry.Result.After!.ToString());
        Assert.Equal(["shop.read"], _authorization.CheckedInUnit);
    }

    [Fact]
    public async Task A_returned_failure_is_audited_as_failed_with_its_message_and_after()
    {
        var runner = Runner(ActionKit.Action("shop.block", run: (_, _) => Task.FromResult(AdminActionResult.Failure("AlreadyBlocked", new { Blocked = true }))));

        var run = await runner.RunAsync("shop.block", Customer, null);

        Assert.Equal(new AdminActionRun(Customer, AdminActionStatus.Failed, Message: "AlreadyBlocked"), run);
        var result = Assert.Single(_audit.Entries).Result!;
        Assert.Equal(AdminAuditOutcome.Failed, result.Outcome);
        Assert.Equal("AlreadyBlocked", result.Reason);
        Assert.NotNull(result.After);
    }

    [Fact]
    public async Task An_exception_is_audited_as_failed_logged_and_shown_as_a_general_error()
    {
        var runner = Runner(ActionKit.Action("shop.block", run: (_, _) => throw new TimeoutException("secret=abc")));

        var run = await runner.RunAsync("shop.block", Customer, null);

        Assert.Equal(new AdminActionRun(Customer, AdminActionStatus.Error), run);
        Assert.Equal("TimeoutException", Assert.Single(_audit.Entries).Failure);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("'shop.block'", StringComparison.Ordinal) && e.Message.Contains("'shop'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_null_result_is_audited_as_failed()
    {
        var runner = Runner(ActionKit.Action("shop.block", run: (_, _) => Task.FromResult<AdminActionResult>(null!)));

        Assert.Equal(AdminActionStatus.Error, (await runner.RunAsync("shop.block", Customer, null)).Status);
        Assert.Equal("InvalidOperationException", Assert.Single(_audit.Entries).Failure);
    }

    [Theory]
    [InlineData(AdminForbiddenReason.MissingPermission)]
    [InlineData(AdminForbiddenReason.MfaRequired)]
    public async Task Forbidden_runs_nothing_and_writes_nothing(AdminForbiddenReason reason)
    {
        var calls = 0;
        _authorization.Granted.Clear();
        _authorization.Denial = reason;
        var runner = Runner(ActionKit.Action("shop.block", run: (_, _) => { calls++; return Task.FromResult(AdminActionResult.Success()); }));

        var run = await runner.RunAsync("shop.block", Customer, null);

        Assert.Equal(new AdminActionRun(Customer, AdminActionStatus.Forbidden, Forbidden: reason), run);
        Assert.Equal(0, calls);
        Assert.Empty(_audit.Entries);
        Assert.DoesNotContain(_log.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task A_forbidden_exception_from_a_checked_service_inside_the_action_is_a_denial()
    {
        var runner = Runner(ActionKit.Action("shop.block", run: (_, _) => throw new AdminForbiddenException("shop.other", AdminForbiddenReason.MissingPermission)));

        var run = await runner.RunAsync("shop.block", Customer, null);

        Assert.Equal(AdminActionStatus.Forbidden, run.Status);
        Assert.Equal("AdminForbiddenException", Assert.Single(_audit.Entries).Failure);
        Assert.DoesNotContain(_log.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task An_unknown_action_is_refused()
    {
        var run = await Runner().RunAsync("shop.unknown", Customer, null);

        Assert.Equal(AdminActionRun.Refused(Customer, AdminActionRefusal.UnknownAction), run);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task A_bulk_only_action_in_a_single_run_is_refused()
    {
        var runner = Runner(ActionKit.Action("shop.block", scope: AdminActionScope.Bulk));

        Assert.Equal(AdminActionRun.Refused(Customer, AdminActionRefusal.Scope), await runner.RunAsync("shop.block", Customer, null));
        Assert.Empty(_audit.Entries);
        Assert.Empty(_authorization.CheckedInUnit);
    }

    [Fact]
    public async Task A_row_only_action_in_a_bulk_run_is_refused()
    {
        var runner = Runner(ActionKit.Action("shop.block", scope: AdminActionScope.Row));

        var bulk = await runner.RunBulkAsync("shop.block", [Customer], null);

        Assert.Equal(AdminActionRefusal.Scope, bulk.Refusal);
        Assert.Empty(bulk.Runs);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_authorization.CheckedInUnit);
    }

    [Theory]
    [InlineData("supplier", "42")]
    [InlineData("customer", "")]
    [InlineData("", "42")]
    public async Task A_target_of_another_user_type_or_not_valid_is_refused(string userType, string userId)
    {
        var runner = Runner(ActionKit.Action("shop.block", userType: "customer"));

        var run = await runner.RunAsync("shop.block", new AdminUserRef(userType, userId), null);

        Assert.Equal(AdminActionStatus.Refused, run.Status);
        Assert.Equal(AdminActionRefusal.Target, run.Refusal);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task A_target_ID_longer_than_the_audit_limit_is_refused()
    {
        var run = await Runner(ActionKit.Action("shop.block")).RunAsync("shop.block", new AdminUserRef("customer", new string('1', 201)), null);

        Assert.Equal(AdminActionRefusal.Target, run.Refusal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task A_required_reason_that_is_missing_is_refused(string? reason)
    {
        var runner = Runner(ActionKit.Action("shop.block", requiresReason: true));

        Assert.Equal(AdminActionRefusal.Reason, (await runner.RunAsync("shop.block", Customer, reason)).Refusal);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task A_reason_longer_than_1000_characters_is_refused_not_cut()
    {
        var runner = Runner(ActionKit.Action("shop.block"));

        Assert.Equal(AdminActionRefusal.Reason, (await runner.RunAsync("shop.block", Customer, new string('r', 1001))).Refusal);
        Assert.Equal(AdminActionStatus.Succeeded, (await runner.RunAsync("shop.block", Customer, " " + new string('r', 1000) + " ")).Status);
    }

    [Fact]
    public async Task An_optional_reason_that_is_empty_is_null()
    {
        string? seen = "x";
        await Runner(ActionKit.Action("shop.block", run: (c, _) => { seen = c.Reason; return Task.FromResult(AdminActionResult.Success()); })).RunAsync("shop.block", Customer, "  ");

        Assert.Null(seen);
    }

    [Fact]
    public async Task More_than_100_targets_are_refused_before_any_run()
    {
        var runner = Runner(ActionKit.Action("shop.block", scope: AdminActionScope.Bulk));
        var targets = Enumerable.Range(0, 101).Select(i => new AdminUserRef("customer", i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToList();

        var bulk = await runner.RunBulkAsync("shop.block", targets, null);

        Assert.Equal(AdminActionRefusal.BulkLimit, bulk.Refusal);
        Assert.Empty(bulk.Runs);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_authorization.CheckedInUnit);

        var hundred = await runner.RunBulkAsync("shop.block", targets[..100], null);
        Assert.Equal(100, hundred.Count(AdminActionStatus.Succeeded));
    }

    [Fact]
    public async Task Bulk_checks_and_audits_each_target_and_keeps_going_after_a_failure()
    {
        var runner = Runner(ActionKit.Action("shop.block", scope: AdminActionScope.RowAndBulk, userType: "customer", run: (c, _) => c.Target.UserId switch
        {
            "2" => Task.FromResult(AdminActionResult.Failure("AlreadyBlocked")),
            "3" => throw new InvalidOperationException("boom"),
            _ => Task.FromResult(AdminActionResult.Success()),
        }));
        AdminUserRef[] targets = [new("customer", "1"), new("customer", "2"), new("customer", "3"), new("supplier", "4"), new("customer", "5")];

        var bulk = await runner.RunBulkAsync("shop.block", targets, null);

        Assert.Equal(
            [AdminActionStatus.Succeeded, AdminActionStatus.Failed, AdminActionStatus.Error, AdminActionStatus.Refused, AdminActionStatus.Succeeded],
            bulk.Runs.Select(r => r.Status));
        Assert.Equal(["1", "2", "3", "5"], _audit.Entries.Select(e => e.Entry.TargetId));
        Assert.Equal(4, _authorization.CheckedInUnit.Count);
        Assert.Equal(0, bulk.NotRun);
    }

    [Fact]
    public async Task Bulk_runs_a_target_that_is_selected_twice_once_and_copies_the_selection()
    {
        var selection = new List<AdminUserRef> { new("customer", "1"), new("customer", "1"), new("customer", "2") };
        var runner = Runner(ActionKit.Action("shop.block", scope: AdminActionScope.Bulk, run: (_, _) =>
        {
            selection.Add(new AdminUserRef("customer", "9")); // the page changes its selection meanwhile
            return Task.FromResult(AdminActionResult.Success());
        }));

        var bulk = await runner.RunBulkAsync("shop.block", selection, null);

        Assert.Equal(["1", "2"], bulk.Runs.Select(r => ((AdminUserRef)r.Target!).UserId));
        Assert.Equal(["1", "2"], _audit.Entries.Select(e => e.Entry.TargetId));
    }

    [Fact]
    public async Task Bulk_checks_the_permission_again_for_every_target()
    {
        var runner = Runner(ActionKit.Action("shop.block", scope: AdminActionScope.Bulk, run: (_, _) =>
        {
            _authorization.Granted.Clear(); // a revoke while the run goes on
            return Task.FromResult(AdminActionResult.Success());
        }));

        var bulk = await runner.RunBulkAsync("shop.block", [new("customer", "1"), new("customer", "2"), new("customer", "3")], null);

        Assert.Equal([AdminActionStatus.Succeeded, AdminActionStatus.Forbidden, AdminActionStatus.Forbidden], bulk.Runs.Select(r => r.Status));
        Assert.Equal(AdminForbiddenReason.MissingPermission, bulk.Forbidden);
        Assert.Equal(["1"], _audit.Entries.Select(e => e.Entry.TargetId));
    }

    [Fact]
    public async Task A_cancel_stops_after_the_current_target()
    {
        using var cancel = new CancellationTokenSource();
        var runner = Runner(ActionKit.Action("shop.block", scope: AdminActionScope.Bulk, run: async (_, _) =>
        {
            await cancel.CancelAsync();
            return AdminActionResult.Success();
        }));

        var bulk = await runner.RunBulkAsync("shop.block", [new("customer", "1"), new("customer", "2"), new("customer", "3")], null, cancel.Token);

        Assert.Equal([AdminActionStatus.Succeeded], bulk.Runs.Select(r => r.Status));
        Assert.Equal(2, bulk.NotRun);
        Assert.Equal(["1"], _audit.Entries.Select(e => e.Entry.TargetId));
    }

    [Fact]
    public async Task A_canceled_target_is_audited_as_failed_and_the_run_stops()
    {
        using var cancel = new CancellationTokenSource();
        var runner = Runner(ActionKit.Action("shop.block", scope: AdminActionScope.Bulk, run: async (_, ct) =>
        {
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return AdminActionResult.Success();
        }));

        var bulk = await runner.RunBulkAsync("shop.block", [new("customer", "1"), new("customer", "2")], null, cancel.Token);

        Assert.Equal([AdminActionStatus.Error], bulk.Runs.Select(r => r.Status));
        Assert.Equal(1, bulk.NotRun);
        Assert.Equal("OperationCanceledException", Assert.Single(_audit.Entries).Failure);
        Assert.DoesNotContain(_log.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task A_canceled_single_run_throws()
    {
        using var cancel = new CancellationTokenSource();
        var runner = Runner(ActionKit.Action("shop.block", run: async (_, ct) =>
        {
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return AdminActionResult.Success();
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync("shop.block", Customer, null, cancel.Token));
        Assert.Equal("OperationCanceledException", Assert.Single(_audit.Entries).Failure);
    }

    private AdminActionRunner Runner(params AdminActionDefinition<AdminUserRef>[] actions)
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b =>
        {
            foreach (var action in actions)
            {
                b.AddAction(action);
            }
        }));
        Assert.Empty(catalog.Errors);
        _authorization.UnitOfWork = _unitOfWork;
        return new AdminActionRunner(catalog, _authorization, _unitOfWork, _audit, new FakeContext(), new ServiceCollection().BuildServiceProvider(), _log);
    }

    private sealed class FakeContext : IAdminContext
    {
        public AdminActor Actor { get; } = new("admin-1", "Admin One", AdminActorKind.Admin);

        public bool IsMfaSession => true;

        public IPAddress? RemoteIp => null;

        public string CorrelationId => "c";
    }
}

/// <summary>Grants a fixed set; records the checks made inside a unit of work.</summary>
internal sealed class FakeAuthorization : IAdminAuthorization
{
    public HashSet<string> Granted { get; } = [];

    public AdminForbiddenReason Denial { get; set; } = AdminForbiddenReason.MissingPermission;

    public List<string> CheckedInUnit { get; } = [];

    public FakeUnitOfWork? UnitOfWork { get; set; }

    public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.FromResult(Granted.Contains(permission));

    public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        if (UnitOfWork is { Active: true })
        {
            CheckedInUnit.Add(permission);
        }

        return Granted.Contains(permission) ? Task.CompletedTask : throw new AdminForbiddenException(permission, Denial);
    }
}

/// <summary>Runs the work and marks it active while it runs.</summary>
internal sealed class FakeUnitOfWork : IAdminUnitOfWork
{
    public bool Active { get; private set; }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        Active = true;
        try
        {
            return await work(cancellationToken);
        }
        finally
        {
            Active = false;
        }
    }
}

/// <summary>The contract of the result-aware WriteAroundAsync, in memory: one record per call.</summary>
internal sealed class FakeAuditLog : IAdminAuditLog
{
    public List<(AdminAuditEntry Entry, AdminAuditResult? Result, string? Failure)> Entries { get; } = [];

    public Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The runner uses the result-aware overload only.");

    public async Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, Func<T, AdminAuditResult> result, CancellationToken cancellationToken = default)
    {
        var index = Entries.Count;
        Entries.Add((entry, null, null));
        T value;
        try
        {
            value = await operation(cancellationToken);
        }
        catch (Exception ex)
        {
            Entries[index] = (entry, null, ex.GetType().Name);
            throw;
        }

        Entries[index] = (entry, result(value), null);
        return value;
    }
}
