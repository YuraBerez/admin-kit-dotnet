using System.Collections.Concurrent;
using System.Net;
using AdminKit.Mcp.Pipeline;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.Mcp.Tests.Pipeline;

/// <summary>The flush of the aggregates: retries, one bucket at a time, the poison bucket, the lost count.</summary>
public sealed class FlushTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly AdminActor Admin = new("a1", "Ada", AdminActorKind.Admin);

    [Fact]
    public async Task A_database_failure_for_3_minutes_drops_no_bucket_and_all_are_written_after_it()
    {
        var (flusher, buffer, sink, time) = Setup();
        sink.Down = true;
        for (var minute = 0; minute < 3; minute++)
        {
            buffer.AddRead(Guid.NewGuid(), Admin, IPAddress.Loopback, "c" + minute, "t", "products", ["1"]);
            time.Advance(TimeSpan.FromMinutes(1));
            for (var tick = 0; tick < 12; tick++)
            {
                await flusher.FlushAsync(all: false, CancellationToken.None);
                time.Advance(TimeSpan.FromSeconds(5));
            }
        }

        Assert.Empty(sink.Written);
        Assert.Equal(3, buffer.Count);
        Assert.True(buffer.Overdue);

        sink.Down = false;
        await flusher.FlushAsync(all: false, CancellationToken.None);

        Assert.Equal(3, sink.Written.Count(e => e.Entry.Action == McpAuditActions.ToolRead));
        Assert.DoesNotContain(sink.Written, e => e.Entry.Action == McpAuditActions.ReadLost);
        Assert.All(sink.Written, e => Assert.Equal(IPAddress.Loopback, e.Ip));
        Assert.Equal(0, buffer.Count);
        Assert.False(buffer.Overdue);
    }

    [Fact]
    public async Task A_bucket_that_keeps_failing_while_others_write_goes_to_read_lost_after_N_ticks()
    {
        var (flusher, buffer, sink, time) = Setup();
        var poison = Guid.NewGuid();
        sink.FailFor = poison;
        buffer.AddRead(poison, Admin, null, "c", "t", "products", ["1", "2"]);
        time.Advance(TimeSpan.FromMinutes(1));

        for (var tick = 0; tick < McpAuditFlusher.PoisonTicks; tick++)
        {
            buffer.AddRead(Guid.NewGuid(), Admin, null, "c", "t", "products", ["x"]);
            time.Advance(TimeSpan.FromMinutes(1));
            await flusher.FlushAsync(all: false, CancellationToken.None);
        }

        var lost = Assert.Single(sink.Written, e => e.Entry.Action == McpAuditActions.ReadLost);
        Assert.Equal(new McpLostAfter(1, 1), lost.Entry.After);
        Assert.Equal(AdminAuditOutcome.Failed, lost.Entry.Outcome);
        Assert.Equal(McpAuditFlusher.PoisonTicks, sink.Written.Count(e => e.Entry.Action == McpAuditActions.ToolRead));
        Assert.Equal((0, 0), buffer.Lost);
        Assert.False(buffer.Overdue);
    }

    [Fact]
    public async Task A_bucket_that_fails_alone_is_kept_with_no_limit_on_the_tries()
    {
        var (flusher, buffer, sink, time) = Setup();
        var token = Guid.NewGuid();
        sink.FailFor = token;
        buffer.AddRead(token, Admin, null, "c", "t", null, []);
        time.Advance(TimeSpan.FromMinutes(1));

        for (var tick = 0; tick < 50; tick++)
        {
            await flusher.FlushAsync(all: false, CancellationToken.None);
        }

        Assert.Equal(1, buffer.Count);
        Assert.Empty(sink.Written);
    }

    [Fact]
    public async Task An_error_that_is_not_a_database_error_drops_only_that_bucket_and_reports_it()
    {
        var (flusher, buffer, sink, time) = Setup();
        var bad = Guid.NewGuid();
        sink.BugFor = bad;
        buffer.AddRead(bad, Admin, null, "c", "t", null, []);
        buffer.AddRead(bad, Admin, null, "c", "t", null, []);
        buffer.AddRead(Guid.NewGuid(), Admin, null, "c", "t", null, []);
        time.Advance(TimeSpan.FromMinutes(1));

        await flusher.FlushAsync(all: false, CancellationToken.None);

        Assert.Single(sink.Written, e => e.Entry.Action == McpAuditActions.ToolRead);
        var lost = Assert.Single(sink.Written, e => e.Entry.Action == McpAuditActions.ReadLost);
        Assert.Equal(new McpLostAfter(2, 1), lost.Entry.After);
        Assert.Equal("system:mcp", lost.Actor.Id);
    }

    [Fact]
    public async Task The_stop_writes_the_current_minute()
    {
        var (flusher, buffer, sink, _) = Setup();
        buffer.AddRead(Guid.NewGuid(), Admin, null, "c", "t", "products", ["1"]);
        buffer.AddDenied(Guid.NewGuid(), Admin, null, "c", http429: true);

        await flusher.StopAsync(CancellationToken.None);

        Assert.Equal(2, sink.Written.Count);
        var denied = Assert.Single(sink.Written, e => e.Entry.Action == McpAuditActions.ToolDenied);
        Assert.Equal(AdminAuditOutcome.Failed, denied.Entry.Outcome);
        Assert.Equal(1, ((McpDeniedAfter)denied.Entry.After!).Http429);
    }

    [Fact]
    public async Task The_tick_removes_the_idle_limit_and_budget_keys()
    {
        var time = new ManualTime(Start);
        var options = new AdminMcpOptions();
        var limits = new McpCallLimits(options, time);
        var budget = new McpRowBudget(options, time);
        var flusher = new McpAuditFlusher(new McpAuditBuffer(time), limits, budget, new FakeSink(), new McpAuditHealth(), time, NullLogger<McpAuditFlusher>.Instance);
        Assert.True(limits.TryCall(Guid.NewGuid(), out _));
        (await budget.ReserveAsync(Grants.None, Guid.NewGuid(), await Entities.ProductsAsync(), 5, CancellationToken.None)).Settle(5);

        time.Advance(TimeSpan.FromMinutes(62));
        await flusher.FlushAsync(all: false, CancellationToken.None);

        Assert.Equal(0, limits.Keys);
        Assert.Equal(0, budget.Keys);
    }

    private static (McpAuditFlusher Flusher, McpAuditBuffer Buffer, FakeSink Sink, ManualTime Time) Setup()
    {
        var time = new ManualTime(Start);
        var options = new AdminMcpOptions();
        var buffer = new McpAuditBuffer(time);
        var sink = new FakeSink();
        var flusher = new McpAuditFlusher(buffer, new McpCallLimits(options, time), new McpRowBudget(options, time), sink, new McpAuditHealth(), time, NullLogger<McpAuditFlusher>.Instance);
        return (flusher, buffer, sink, time);
    }

    /// <summary>A sink that keeps the entries, or fails like a database.</summary>
    private sealed class FakeSink : IMcpAuditSink
    {
        public ConcurrentQueue<(AdminActor Actor, AdminAuditEntry Entry, IPAddress? Ip)> Written { get; } = new();

        public bool Down { get; set; }

        public Guid? FailFor { get; set; }

        public Guid? BugFor { get; set; }

        public Task WriteAsync(AdminActor actor, AdminAuditEntry entry, IPAddress? ip, string correlationId, CancellationToken cancellationToken)
        {
            var tid = entry.After switch
            {
                McpReadAfter r => r.Tid,
                McpDeniedAfter d => d.Tid,
                _ => Guid.Empty,
            };
            if (Down || tid == FailFor)
            {
                throw new TimeoutException("The database did not answer.");
            }

            if (tid == BugFor)
            {
                throw new ArgumentException("A bad value.");
            }

            Written.Enqueue((actor, entry, ip));
            return Task.CompletedTask;
        }
    }
}
