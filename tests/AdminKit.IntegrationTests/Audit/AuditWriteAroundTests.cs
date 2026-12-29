using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AdminKit.IntegrationTests.Audit;

/// <summary>
/// <see cref="IAdminAuditLog.WriteAroundAsync{T}"/>: an attempted entry commits before the call,
/// and the result entry points to it with <c>attempt_id</c>.
/// </summary>
public sealed class AuditWriteAroundTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws(':', a.outcome, r.outcome, r.reason), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted'
        """;

    [Fact]
    public async Task Success_commits_the_attempt_before_the_call_and_a_paired_succeeded_entry_after_it()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));
        object? seenDuringCall = null;

        var result = await LogOf(host).WriteAroundAsync(
            new AdminAuditEntry("orders.refund", "order", "42", new { Status = "paid" }, new { Status = "refunded", Token = "t-1" }, "customer request"),
            async ct =>
            {
                seenDuringCall = await Sql.ScalarAsync(db.Superuser, "SELECT string_agg(outcome, ',') FROM admin.audit_entries");
                return 7;
            },
            CancellationToken.None);

        Assert.Equal(7, result);
        Assert.Equal("attempted", seenDuringCall);
        Assert.Equal("attempted:succeeded:customer request", await Sql.ScalarAsync(db.Superuser, Pairs));
        Assert.Equal(2L, await Sql.ScalarAsync(db.Superuser, """
            SELECT count(*) FROM admin.audit_entries
            WHERE action = 'orders.refund' AND target_type = 'order' AND target_id = '42'
              AND before->>'Status' = 'paid' AND after->>'Token' = '***'
            """));
        Assert.Equal(true, await Sql.ScalarAsync(db.Superuser, "SELECT (SELECT attempt_id FROM admin.audit_entries WHERE outcome = 'attempted') IS NULL"));
    }

    [Fact]
    public async Task A_call_that_throws_gives_a_failed_entry_with_the_exception_type_and_the_exception_reaches_the_caller()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => LogOf(host).WriteAroundAsync<int>(
            new AdminAuditEntry("orders.refund", "order", "42", Reason: "customer request"),
            _ => throw new TimeoutException("secret=abc"),
            CancellationToken.None));

        Assert.Equal("secret=abc", ex.Message);
        Assert.Equal("attempted:failed:TimeoutException", await Sql.ScalarAsync(db.Superuser, Pairs));
        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries WHERE reason LIKE '%abc%'"));
    }

    [Fact]
    public async Task A_canceled_call_keeps_the_attempted_entry_and_writes_a_failed_result()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LogOf(host).WriteAroundAsync(
            new AdminAuditEntry("orders.refund", "order", "42"),
            async ct =>
            {
                await cancel.CancelAsync();
                ct.ThrowIfCancellationRequested();
                return 1;
            },
            cancel.Token));

        Assert.Equal("attempted:failed:OperationCanceledException", await Sql.ScalarAsync(db.Superuser, Pairs));
        Assert.Equal(2L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries"));
    }

    [Fact]
    public async Task A_returned_failure_is_recorded_as_failed_with_its_message_and_its_after_snapshot()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));

        var result = await LogOf(host).WriteAroundAsync(
            new AdminAuditEntry("orders.refund", "order", "42", new { Status = "paid" }),
            _ => Task.FromResult(new StoreResult(false, "declined", "paid")),
            r => r.Ok ? AdminAuditResult.Succeeded(new { r.Status }) : AdminAuditResult.Failed(r.Message, new { r.Status }));

        Assert.False(result.Ok);
        Assert.Equal("attempted:failed:declined", await Sql.ScalarAsync(db.Superuser, Pairs));
        Assert.Equal("paid|paid", await Sql.ScalarAsync(db.Superuser,
            "SELECT concat_ws('|', before->>'Status', after->>'Status') FROM admin.audit_entries WHERE outcome = 'failed'"));
    }

    [Fact]
    public async Task The_after_snapshot_is_taken_after_the_call()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));
        var order = new Order { Status = "paid" };

        await LogOf(host).WriteAroundAsync(
            new AdminAuditEntry("orders.refund", "order", "42", new { order.Status }, Reason: "customer request"),
            _ =>
            {
                order.Status = "refunded";
                return Task.FromResult(new StoreResult(true, null, order.Status));
            },
            r => AdminAuditResult.Succeeded(new { r.Status, Secret = "s-1" }));

        Assert.Equal("attempted:succeeded:customer request", await Sql.ScalarAsync(db.Superuser, Pairs));
        Assert.Equal("paid||paid|refunded|***", await Sql.ScalarAsync(db.Superuser, """
            SELECT concat_ws('|', a.before->>'Status', coalesce(a.after::text, ''), r.before->>'Status', r.after->>'Status', r.after->>'Secret')
            FROM admin.audit_entries a JOIN admin.audit_entries r ON r.attempt_id = a.id
            """));
    }

    [Fact]
    public async Task A_mapper_that_throws_after_a_successful_call_writes_no_result_and_returns_the_result()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));
        var calls = 0;

        var result = await LogOf(host).WriteAroundAsync(
            new AdminAuditEntry("orders.refund", "order", "42"),
            _ => Task.FromResult(++calls),
            _ => throw new FormatException());

        Assert.Equal((1, 1), (result, calls));
        Assert.Equal("attempted", await Sql.ScalarAsync(db.Superuser, Pairs));
        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries"));
    }

    [Fact]
    public async Task A_mapper_that_returns_null_after_a_successful_call_writes_no_result_and_returns_the_result()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));

        var result = await LogOf(host).WriteAroundAsync(new AdminAuditEntry("orders.refund", "order", "42"), _ => Task.FromResult("done"), _ => null!);

        Assert.Equal("done", result);
        Assert.Equal("attempted", await Sql.ScalarAsync(db.Superuser, Pairs));
        Assert.Equal(1L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries"));
    }

    [Fact]
    public async Task A_result_entry_that_cannot_be_written_leaves_the_attempt_and_returns_the_result()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));

        var result = await LogOf(host).WriteAroundAsync(new AdminAuditEntry("orders.refund", "order", "42"), async _ =>
        {
            await Sql.ExecAsync(db.Owner, $"REVOKE INSERT ON admin.audit_entries FROM \"{db.RuntimeRole}\"");
            return "done";
        }, CancellationToken.None);

        Assert.Equal("done", result);
        Assert.Equal("attempted", await Sql.ScalarAsync(db.Superuser, Pairs));
    }

    [Fact]
    public async Task An_attempt_that_cannot_be_written_throws_and_the_call_does_not_run()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        await Sql.ExecAsync(db.Owner, $"REVOKE INSERT ON admin.audit_entries FROM \"{db.RuntimeRole}\"");
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));
        var called = false;

        await Assert.ThrowsAnyAsync<Exception>(() => LogOf(host).WriteAroundAsync(new AdminAuditEntry("orders.refund", "order", "42"), _ =>
        {
            called = true;
            return Task.FromResult(1);
        }, CancellationToken.None));

        Assert.False(called);
    }

    [Fact]
    public async Task Inside_a_unit_or_with_an_entry_that_is_not_valid_it_throws_and_the_call_does_not_run()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));
        var log = LogOf(host);
        var called = false;
        Func<CancellationToken, Task<int>> call = _ =>
        {
            called = true;
            return Task.FromResult(1);
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Services.GetRequiredService<IAdminUnitOfWork>().ExecuteAsync(
            ct => log.WriteAroundAsync(new AdminAuditEntry("orders.refund", "order", "42"), call, ct)));
        await Assert.ThrowsAsync<ArgumentException>(() => log.WriteAroundAsync(new AdminAuditEntry("Orders", "order", "42"), call, CancellationToken.None));

        Assert.False(called);
        Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries"));
    }

    [Fact]
    public async Task The_outcome_of_the_entry_is_ignored()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime));

        await LogOf(host).WriteAroundAsync(new AdminAuditEntry("orders.refund", "order", "42") { Outcome = AdminAuditOutcome.Failed }, _ => Task.FromResult(1), CancellationToken.None);

        Assert.Equal("attempted:succeeded", await Sql.ScalarAsync(db.Superuser, Pairs));
    }

    private sealed record StoreResult(bool Ok, string? Message, string Status);

    private sealed class Order
    {
        public string Status { get; set; } = "";
    }

    private static IAdminAuditLog LogOf(IHost host) =>
        host.Services.CreateScope().ServiceProvider.GetRequiredService<IAdminAuditLog>();
}
